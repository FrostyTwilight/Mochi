namespace Mochi.Protocol.Messages
{
    public static class ToolcallIds
    {
        public const char Separator = ':';

        public static string Create(string toolCallId)
        {
            return $"{Guid.NewGuid():N}{Separator}{toolCallId}";
        }

        public static string GetProviderId(string storedToolCallId)
        {
            var separatorIndex = storedToolCallId.IndexOf(Separator);
            if (separatorIndex > 0 &&
                Guid.TryParseExact(storedToolCallId[..separatorIndex], "N", out _))
            {
                return storedToolCallId[(separatorIndex + 1)..];
            }
            return storedToolCallId;
        }
    }
}
