using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Text;

namespace FalconSoft.SqlData.SqlCommands
{
    public interface IBulkInsertCommand
    {
        ChangeSummary Execute(IDbConnection connection, DataTable data, string tableName, bool createNew = true);
    }
}
