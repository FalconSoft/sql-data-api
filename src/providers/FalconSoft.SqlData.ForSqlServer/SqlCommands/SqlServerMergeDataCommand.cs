using FalconSoft.SqlData.SqlCommands;
using System;
using System.Collections.Generic;
using System.Text;

namespace FalconSoft.SqlData.ForSqlServer.SqlCommands
{
    public class SqlServerMergeDataCommand: MergeDataCommand
    {
        public SqlServerMergeDataCommand() : base(new SqlServerBulkInsertCommand()) { }

        protected override string AddCollateText => "COLLATE DATABASE_DEFAULT";
    }
}
