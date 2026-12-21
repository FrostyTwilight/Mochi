using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Data
{
    internal class AppGlobalContext(
        IServiceProvider serviceProvider
        )
    {
        private readonly IServiceProvider _serviceProvider = serviceProvider;

        public IServiceProvider CommandProvider { get; private set; } = serviceProvider;

        public void SetCommandProvider(IServiceProvider? serviceProvider)
        {
            CommandProvider = serviceProvider ?? _serviceProvider;
        }
    }
}
