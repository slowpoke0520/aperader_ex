using ApeRadar.Models;
using System;
using System.Collections.ObjectModel;

namespace ApeRadar.Utils
{
    static internal class NotificationMessageUtils
    {
        public static ObservableCollection<NotificationMessage> NotificationMessageCollection { get; } = new();

        public static void CreateMessage(MessageType type, string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
                NotificationMessageCollection.Add(new NotificationMessage(DateTimeOffset.Now, type, message));
        }
    }
}
