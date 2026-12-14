using FalconSoft.SqlData.SqlCommands;
using System;
using System.Collections.Generic;
using System.Text;

namespace FalconSoft.SqlData.ForSqlServer.SqlCommands
{
    public class SqlServerAppendDataCommand: AppendDataCommand
    {
        public SqlServerAppendDataCommand() : base(new SqlServerBulkInsertCommand()) { }
    }
}
