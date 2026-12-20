namespace Mochi.Cli
{
    internal sealed class BackendRestartPolicy
    {
        public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
        public static readonly TimeSpan PassiveExitWindow = TimeSpan.FromSeconds(10);
        public const int MaxPassiveExits = 3;

        private readonly Queue<DateTime> _passiveExitTimes = new();
        private long _userCommandVersion;
        private long _lastExitUserCommandVersion;

        public void RecordUserCommand()
        {
            _userCommandVersion++;
        }

        public bool DecideRestart(DateTime utcNow)
        {
            var userSentCommand =
                _userCommandVersion != _lastExitUserCommandVersion;
            _lastExitUserCommandVersion = _userCommandVersion;
            if (userSentCommand)
            {
                _passiveExitTimes.Clear();
                return true;
            }

            _passiveExitTimes.Enqueue(utcNow);
            while (_passiveExitTimes.Count > 0 &&
                   utcNow - _passiveExitTimes.Peek() > PassiveExitWindow)
            {
                _passiveExitTimes.Dequeue();
            }
            return _passiveExitTimes.Count < MaxPassiveExits;
        }
    }
}
