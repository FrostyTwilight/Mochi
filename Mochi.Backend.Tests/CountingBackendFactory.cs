using Mochi.Client;
using Mochi.Client.Sessions;

namespace Mochi.Backend.Tests;

internal sealed class CountingBackendFactory : IBackendFactory
{
    private int _created;

    public int Created => Volatile.Read(ref _created);

    public BackendController Create(BackendProfile profile)
    {
        Interlocked.Increment(ref _created);
        return new BackendController(new BackendControllerOptions
        {
            BackendExecutablePath = profile.BackendExecutablePath,
            WorkingDirectory = profile.WorkingDirectory,
            SnapshotPath = profile.SnapshotPath
        });
    }
}
