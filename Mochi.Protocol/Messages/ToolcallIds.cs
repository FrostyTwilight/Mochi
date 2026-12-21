namespace Mochi.Protocol.Messages
{
    public static class ToolcallIds
    {
        public const char Separator = ':';

        public static string Create(string sessionId, long messageId, string toolCallId)
        {
            return $"{sessionId}{Separator}{messageId}{Separator}{toolCallId}";
        }
    }
}
