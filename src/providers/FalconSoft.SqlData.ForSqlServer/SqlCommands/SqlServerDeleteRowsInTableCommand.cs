using FalconSoft.SqlData.SqlCommands;
using System;
using System.Collections.Generic;
using System.Text;

namespace FalconSoft.SqlData.ForSqlServer.SqlCommands
{
    public class SqlServerDeleteRowsInTableCommand : DeleteRowsInTableCommand
    {
        public SqlServerDeleteRowsInTableCommand() : base(new SqlServerBulkInsertCommand()) { }

    }
}
