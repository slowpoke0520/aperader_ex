using System;

namespace ApeRadar.Models
{
    public enum MessageType
    {
        INFO,
        ERROR,
    }
    internal sealed class NotificationMessage
    {
        public DateTimeOffset Time { get; }
        public MessageType Type { get; }
        public string Message { get; }

        public NotificationMessage(DateTimeOffset time, MessageType type, string message)
        {
            Time = time;
            Type = type;
            Message = message;
        }
    }
}
