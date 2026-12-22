namespace Mochi.Client.Sessions
{
    public sealed class BackendFactory : IBackendFactory
    {
        public BackendController Create(BackendProfile profile)
        {
            return new BackendController(new BackendControllerOptions
            {
                BackendExecutablePath = profile.BackendExecutablePath,
                WorkingDirectory = profile.WorkingDirectory,
                SnapshotPath = profile.SnapshotPath,
                ApiKey = profile.ApiKey
            });
        }
    }
}
