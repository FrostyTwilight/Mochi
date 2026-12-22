using Mochi.Client;
using Mochi.Client.Sessions;

namespace Mochi.Backend.Tests;

internal sealed class CountingBackendFactory : IBackendFactory
{
    private readonly Lock _gate = new();
    private readonly List<BackendController> _controllers = [];
    private int _created;

    public int Created => Volatile.Read(ref _created);
    public int Running
    {
        get
        {
            lock (_gate)
            {
                return _controllers.Count(controller => controller.IsRunning);
            }
        }
    }

    public BackendController Create(BackendProfile profile)
    {
        Interlocked.Increment(ref _created);
        var controller = new BackendController(new BackendControllerOptions
        {
            BackendExecutablePath = profile.BackendExecutablePath,
            WorkingDirectory = profile.WorkingDirectory,
            SnapshotPath = profile.SnapshotPath,
            ApiKey = profile.ApiKey
        });
        lock (_gate)
        {
            _controllers.Add(controller);
        }
        return controller;
    }
}
