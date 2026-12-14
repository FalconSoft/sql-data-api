using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FalconSoft.SqlData.Common
{
    public class UiFriendlyException: Exception
    {
        public UiFriendlyException(string message) : base(message) { }

    }
}
