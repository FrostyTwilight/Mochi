using Mochi.Protocol.Messages;

namespace Mochi.Backend.Tests;

public sealed class MessageKindTests
{
    [Fact]
    public void ReminderIsRemovedWithoutRenumberingPersistedKinds()
    {
        Assert.False(Enum.IsDefined(typeof(Message.MessageKind), 7));
        Assert.Equal(8, (int)Message.MessageKind.Annotation);
        Assert.Equal(9, (int)Message.MessageKind.Compact);
    }
}
