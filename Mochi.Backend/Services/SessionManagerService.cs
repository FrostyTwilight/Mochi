using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Data;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Services
{
    internal class SessionManagerService(
        AppGlobalContext _context,
        IServiceProvider _serviceProvider,
        SessionCatalogService _catalog,
        GlobalEventService _events,
        BackendStateService _state
        ) : IAsyncDisposable
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private IServiceScope? _sessionScope;

        public async Task ExitSessionAsync()
        {
            await _gate.WaitAsync();
            try
            {
                await ExitSessionCoreAsync();
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<string> CreateSessionAsync(CancellationToken cancellationToken = default)
        {
            var sessionId = Guid.NewGuid().ToString("N");
            await OpenSessionAsync(sessionId, cancellationToken);
            return sessionId;
        }

        public async Task OpenSessionAsync(string guid, CancellationToken cancellationToken = default)
        {
            var sessionId = Guid.Parse(guid).ToString("N");

            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (_state.IsHot)
                {
                    throw new InvalidOperationException(
                        "A hot backend cannot open or switch sessions.");
                }
                try
                {
                    await LoadSessionAsync(sessionId, cancellationToken);
                }
                catch (Exception ex)
                {
                    _events.Publish(new()
                    {
                        Kind = GlobalEvent.EventKind.SessionLoadFailed,
                        SessionId = sessionId,
                        Error = BackendError.FromException(ex)
                    });
                    throw;
                }

                _events.Publish(new()
                {
                    Kind = GlobalEvent.EventKind.SessionLoaded,
                    SessionId = sessionId
                });
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task LoadSessionAsync(string sessionId, CancellationToken cancellationToken)
        {
            // A backend has at most one loaded session. Release the current one
            // before opening another, and leave the manager detached if the new
            // session's lock is already owned by someone else.
            await ExitSessionCoreAsync();

            var scope = _serviceProvider.CreateAsyncScope();
            var opened = false;
            try
            {
                var fileService = scope.ServiceProvider.GetRequiredService<SessionFileService>();
                fileService.SetId(sessionId);

                // Every opened session has a metadata file and a row in the
                // persistent session table before it can serve commands.
                var metadata = scope.ServiceProvider.GetRequiredService<SessionMetadataService>();
                await metadata.GetAsync(cancellationToken);

                _sessionScope = scope;
                _context.SetCommandProvider(scope.ServiceProvider);
                opened = true;
            }
            finally
            {
                if (!opened)
                {
                    await scope.DisposeAsync();
                }
            }
        }

        public Task<List<SessionMetadata>> QuerySessionsAsync(string? search = null,
            CancellationToken cancellationToken = default)
        {
            return _catalog.QuerySessionsAsync(search, cancellationToken);
        }

        public BackendStatus GetStatus()
        {
            var sessionId = _sessionScope is null
                ? ""
                : _sessionScope.ServiceProvider
                    .GetRequiredService<SessionInstanceService>().CurrentSessionId;
            return new BackendStatus
            {
                IsIdle = sessionId.Length == 0,
                SessionId = sessionId,
                IsHot = _state.IsHot
            };
        }

        public Task<SessionMetadata> GetMetadataAsync(CancellationToken cancellationToken = default)
        {
            return GetCurrentMetadataService().GetAsync(cancellationToken);
        }

        public Task<SessionMetadata> SetMetadataAsync(SessionMetadata metadata,
            CancellationToken cancellationToken = default)
        {
            return GetCurrentMetadataService().SetAsync(metadata, cancellationToken);
        }

        public Task<SessionMetadata> GetSessionMetadataAsync(string guid,
            CancellationToken cancellationToken = default)
        {
            var sessionId = Guid.Parse(guid).ToString("N");
            return _catalog.GetSessionMetadataAsync(sessionId, cancellationToken);
        }

        private SessionMetadataService GetCurrentMetadataService()
        {
            if (_sessionScope is null)
            {
                throw new InvalidOperationException(
                    "A session must be open before accessing its metadata.");
            }
            return _sessionScope.ServiceProvider.GetRequiredService<SessionMetadataService>();
        }

        private async Task ExitSessionCoreAsync()
        {
            _context.SetCommandProvider(null);

            var scope = _sessionScope;
            _sessionScope = null;

            if(scope != null)
            {
                await ((IAsyncDisposable)scope).DisposeAsync();
            }
        }

        async ValueTask IAsyncDisposable.DisposeAsync()
        {
            await _gate.WaitAsync();
            try
            {
                await ExitSessionCoreAsync();
            }
            finally
            {
                _gate.Release();
            }
        }

    }
}
