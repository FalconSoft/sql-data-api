using System;
using System.Collections.Generic;
using System.Text;

namespace FalconSoft.SqlData.Models
{
    public class SaveInfo
    {
        public int Inserted { get; set; }

        public int Updated { get; set; }

        public int Deleted { get; set; }
    }

    public class AppendDataDto
    {
        public Dictionary<string, object>[] Items { get; set; }

        public Table TableData { get; set; }

        public string[] PrimaryKeys { get; set; }
    }

    public class SaveDataDto : AppendDataDto    
    {
        public Dictionary<string, object>[] ItemsToDelete { get; set; }
    }

    public class ChangeSummary
    {
        public int Inserted { get; set; }

        public int Deleted { get; set; }

        public int Updated { get; set; }

        public int Fetched { get; set; }

    }
}
