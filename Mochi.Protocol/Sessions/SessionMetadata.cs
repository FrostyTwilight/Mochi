using System.ComponentModel.DataAnnotations;

namespace Mochi.Protocol.Sessions
{
    public class SessionMetadata
    {
        [Key]
        public string SessionId { get; set; } = "";

        public string SummaryName { get; set; } = "";

        public string Workspace { get; set; } = "";

        public bool IsInvalid { get; set; }

        /// <summary>
        /// UTC Unix time in milliseconds. Used to order sessions in query results.
        /// </summary>
        public long CreatedAt { get; set; }
    }
}
