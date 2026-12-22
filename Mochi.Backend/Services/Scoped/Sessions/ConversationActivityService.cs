namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal sealed class ConversationActivityService
    {
        private readonly Lock _gate = new();
        private bool _compacting;

        public bool IsCompacting
        {
            get
            {
                lock (_gate)
                {
                    return _compacting;
                }
            }
        }

        public void BeginCompaction()
        {
            lock (_gate)
            {
                if (_compacting)
                {
                    throw new InvalidOperationException(
                        "The conversation is already being compacted.");
                }
                _compacting = true;
            }
        }

        public void EndCompaction()
        {
            lock (_gate)
            {
                _compacting = false;
            }
        }
    }
}
