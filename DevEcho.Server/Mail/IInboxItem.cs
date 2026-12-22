namespace DevEcho.Server.Mail;

/// <summary>What the cleaner needs to know about anything the inbox keeps.</summary>
public interface IInboxItem
{
    Guid Id { get; }

    DateTime ReceivedAt { get; }

    /// <summary>Bytes it counts for against <see cref="MailOptions.MaxStoredBytes"/>.</summary>
    long Size { get; }
}
