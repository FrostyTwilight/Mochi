using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class SessionInstanceService(
        SessionFileService _file
        )
    {
        public string CurrentSessionId => _file.SessionId;

    }
}
