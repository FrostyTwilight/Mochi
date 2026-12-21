namespace Mochi.Protocol.Messages
{
    public static class ToolcallIds
    {
        public const char Separator = ':';

        public static string Create(string toolCallId)
        {
            return $"{Guid.NewGuid():N}{Separator}{toolCallId}";
        }
    }
}
