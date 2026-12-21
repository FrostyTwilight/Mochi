namespace Mochi.Client.Sessions
{
    public interface IBackendFactory
    {
        BackendController Create(BackendProfile profile);
    }
}
