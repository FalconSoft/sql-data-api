using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FalconSoft.SqlDataApi.Security;
using Microsoft.Extensions.Options;

namespace FalconSoft.SqlDataApi.Connections;

/// <summary>
/// The connections the server knows: the ones in its configuration (read-only) plus the ones saved through
/// the API in one JSON file, where passwords and connection strings are encrypted (<see cref="SecretProtector"/>).
/// Thread-safe.
/// </summary>
public sealed partial class ConnectionStore
{
    private static readonly JsonSerializerOptions FileJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Dictionary<string, ConnectionDefinition> _configured = new(StringComparer.OrdinalIgnoreCase);
    private readonly SecretProtector _protector;
    private readonly string? _filePath;
    private readonly Lock _gate = new();
    private List<ConnectionDefinition>? _stored;

    public ConnectionStore(IOptions<SqlDataApiOptions> options, SecretProtector protector)
    {
        _protector = protector;
        _filePath = string.IsNullOrWhiteSpace(options.Value.ConnectionsFile)
            ? null
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.Value.ConnectionsFile.Trim()));

        foreach (var (name, c) in options.Value.Connections)
        {
            ValidateName(name);
            _configured[name] = new ConnectionDefinition
            {
                Name = name,
                Type = c.Type,
                Description = NullIfBlank(c.Description),
                ConnectionString = NullIfBlank(c.ConnectionString),
                Server = NullIfBlank(c.Server),
                Database = NullIfBlank(c.Database),
                User = NullIfBlank(c.User),
                Password = string.IsNullOrEmpty(c.Password) ? null : c.Password,
                Options = NullIfBlank(c.Options),
                AnonymousAccess = c.AnonymousAccess,
                Source = ConnectionSource.Configuration,
            };
        }
    }

    /// <summary>True when the API can create, change and delete connections.</summary>
    public bool IsWritable => _filePath is not null;

    /// <summary>
    /// Every connection, sorted by name, for listings. Secrets of saved connections stay as they are stored
    /// (encrypted), so a listing works even when one of them can no longer be decrypted; use <see cref="Find"/>
    /// to connect.
    /// </summary>
    public IReadOnlyList<ConnectionDefinition> GetAll()
    {
        lock (_gate)
        {
            return _configured.Values
                .Concat(Load().Where(c => !_configured.ContainsKey(c.Name)))
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c => c.Clone())
                .ToList();
        }
    }

    /// <summary>The connection with its secrets, or null.</summary>
    public ConnectionDefinition? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        lock (_gate)
        {
            if (_configured.TryGetValue(name, out var configured))
            {
                return configured.Clone();
            }

            var stored = FindStored(name);
            return stored is null ? null : Reveal(stored);
        }
    }

    /// <summary>
    /// Creates or replaces a connection in the connections file. For an existing connection a null password or
    /// connection string keeps the stored one and an empty string clears it.
    /// </summary>
    public ConnectionDefinition Save(string name, ConnectionInput input)
    {
        name = (name ?? "").Trim();
        ValidateName(name);
        RequireWritable();

        lock (_gate)
        {
            if (_configured.ContainsKey(name))
            {
                throw SqlDataApiException.Conflict($"Connection '{name}' is defined in the server configuration and cannot be changed through the API.");
            }

            var items = Load();
            var existing = FindStored(name);
            var previous = existing is null ? null : Reveal(existing);

            var record = new ConnectionDefinition
            {
                Name = existing?.Name ?? name,
                Type = input.Type,
                Description = NullIfBlank(input.Description),
                ConnectionString = NullIfBlank(input.ConnectionString ?? previous?.ConnectionString),
                Server = NullIfBlank(input.Server),
                Database = NullIfBlank(input.Database),
                User = NullIfBlank(input.User),
                Password = input.Password ?? previous?.Password,
                Options = NullIfBlank(input.Options),
                AnonymousAccess = input.AnonymousAccess > AccessLevel.Read ? AccessLevel.Read : input.AnonymousAccess,
                Source = ConnectionSource.Store,
            };
            if (string.IsNullOrEmpty(record.Password))
            {
                record.Password = null;
            }

            // Fails here, before anything is written, when the definition cannot produce a connection string.
            ProviderFactory.BuildConnectionString(record);

            var toStore = record.Clone();
            toStore.Password = _protector.Protect(record.Password);
            toStore.ConnectionString = _protector.Protect(record.ConnectionString);

            if (existing is not null)
            {
                items[items.IndexOf(existing)] = toStore;
            }
            else
            {
                items.Add(toStore);
            }

            Persist(items);
            return record;
        }
    }

    /// <summary>Removes a connection from the connections file. False when there is none with that name.</summary>
    public bool Delete(string name)
    {
        RequireWritable();

        lock (_gate)
        {
            if (_configured.ContainsKey(name ?? ""))
            {
                throw SqlDataApiException.Conflict($"Connection '{name}' is defined in the server configuration and cannot be deleted through the API.");
            }

            var items = Load();
            var existing = FindStored(name);
            if (existing is null)
            {
                return false;
            }

            items.Remove(existing);
            Persist(items);
            return true;
        }
    }

    /// <summary>Letters, digits, <c>_</c>, <c>-</c> and <c>.</c>; starts with a letter or digit; at most 64 characters.</summary>
    public static void ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || !NamePattern().IsMatch(name))
        {
            throw SqlDataApiException.BadRequest(
                "A connection name starts with a letter or a digit and has only letters, digits, '_', '-' and '.' (64 characters at most).");
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.\-]{0,63}$")]
    private static partial Regex NamePattern();

    // ---- file -------------------------------------------------------------------------------------

    private sealed class StoreFile
    {
        public int Version { get; set; } = 1;

        public List<ConnectionDefinition> Connections { get; set; } = [];
    }

    private void RequireWritable()
    {
        if (_filePath is null)
        {
            throw SqlDataApiException.Conflict(
                $"This server takes its connections from the configuration only. Set {SqlDataApiOptions.SectionName}:{nameof(SqlDataApiOptions.ConnectionsFile)} to manage connections through the API.");
        }
    }

    private List<ConnectionDefinition> Load()
    {
        if (_stored is not null)
        {
            return _stored;
        }

        if (_filePath is null || !File.Exists(_filePath))
        {
            return _stored = [];
        }

        using var stream = File.OpenRead(_filePath);
        var file = JsonSerializer.Deserialize<StoreFile>(stream, FileJson);
        var items = file?.Connections ?? [];
        foreach (var item in items)
        {
            item.Source = ConnectionSource.Store;
        }

        return _stored = items;
    }

    private void Persist(List<ConnectionDefinition> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath!)!);
        var temp = _filePath + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, new StoreFile { Connections = items }, FileJson);
        }

        if (!OperatingSystem.IsWindows())
        {
            // The file holds (encrypted) credentials: the owner only.
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(temp, _filePath!, overwrite: true);
        _stored = items;
    }

    private ConnectionDefinition? FindStored(string? name) =>
        Load().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    private ConnectionDefinition Reveal(ConnectionDefinition stored)
    {
        var copy = stored.Clone();
        copy.Password = _protector.Unprotect(stored.Password);
        copy.ConnectionString = _protector.Unprotect(stored.ConnectionString);
        return copy;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
