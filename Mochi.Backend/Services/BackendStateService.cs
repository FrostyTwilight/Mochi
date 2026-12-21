namespace Mochi.Backend.Services
{
    internal sealed class BackendStateService
    {
        private readonly Lock _gate = new();
        private bool _isHot;

        public bool IsHot
        {
            get
            {
                lock (_gate)
                {
                    return _isHot;
                }
            }
        }

        public void MarkHot()
        {
            lock (_gate)
            {
                _isHot = true;
            }
        }
    }
}
