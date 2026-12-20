using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Data;
using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Services
{
    internal class SessionManagerService(
        AppGlobalContext _context,
        IServiceProvider _serviceProvider
        )
    {
        private IServiceScope? _sessionScope;

        public async Task ExitSessionAsync()
        {
            if(_sessionScope != null)
            {
                await ((IAsyncDisposable)_sessionScope).DisposeAsync();
            }
            
            _sessionScope = null;
            _context.SetCommandProvider(null);
        }

        public async Task<string> CreateSessionAsync()
        {
            var guid = Guid.NewGuid();
            await OpenSessionAsync(guid.ToString());
            return guid.ToString("N");
        }

        public async Task OpenSessionAsync(string guid)
        {
            var g = Guid.Parse(guid);

            await ExitSessionAsync();

            _sessionScope = _serviceProvider.CreateAsyncScope();

            var fs = _sessionScope.ServiceProvider.GetRequiredService<SessionFileService>();
            fs.SetId(g.ToString("N"));


            _context.SetCommandProvider(_sessionScope.ServiceProvider);
        }
    }
}
