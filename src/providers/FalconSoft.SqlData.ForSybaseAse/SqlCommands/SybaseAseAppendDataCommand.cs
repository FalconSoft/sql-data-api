using FalconSoft.SqlData.SqlCommands;
using System;
using System.Collections.Generic;
using System.Text;

namespace FalconSoft.SqlData.ForSybaseAse.SqlCommands
{
    public class SybaseAseAppendDataCommand: AppendDataCommand
    {
        public SybaseAseAppendDataCommand() : base(new SybaseAseBulkInsertCommand()) { }
    }
}
