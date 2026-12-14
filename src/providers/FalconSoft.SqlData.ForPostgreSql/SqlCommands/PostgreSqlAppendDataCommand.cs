using FalconSoft.SqlData.SqlCommands;
using System;
using System.Collections.Generic;
using System.Text;

namespace FalconSoft.SqlData.ForPostgreSql.SqlCommands
{
    public class PostgreSqlAppendDataCommand: AppendDataCommand
    {
        public PostgreSqlAppendDataCommand() : base(new PostgreSqlBulkInsertCommand()) { }

        public override string TempTablePrefix => "";

    }
}
