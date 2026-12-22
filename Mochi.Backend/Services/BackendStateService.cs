namespace Mochi.Backend.Services
{
    internal sealed class BackendStateService
    {
        private readonly Lock _gate = new();
        private bool _isHot;
        private bool _canBeHot = true;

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
                if (_canBeHot)
                {
                    _isHot = true;
                }
            }
        }

        public bool ProhibitHot()
        {
            lock (_gate)
            {
                if (_isHot)
                {
                    return false;
                }
                _canBeHot = false;
                return true;
            }
        }
    }
}
