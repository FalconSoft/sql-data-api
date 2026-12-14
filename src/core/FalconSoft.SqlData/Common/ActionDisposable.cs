using System;

namespace FalconSoft.SqlData.Common
{
    /// <summary>Runs the given action once on dispose (used to detach event handlers).</summary>
    public sealed class ActionDisposable : IDisposable
    {
        private Action _onDispose;

        public ActionDisposable(Action onDispose)
        {
            _onDispose = onDispose;
        }

        public void Dispose()
        {
            var action = _onDispose;
            _onDispose = null;
            action?.Invoke();
        }
    }
}
