using Ah.Core.Json;

namespace Ah.Commands;

/// <summary>Sends one mailbox event under one id to several boxes.</summary>
public interface IRosterEventMail
{
    /// <summary>Sends the event <paramref name="eventName"/> with id <paramref name="id"/> to each of <paramref name="recipients"/> and returns the addresses it reached; one that cannot be reached is left out.</summary>
    IReadOnlyList<string> SendEvent(string cwd, string hierarchyDir, string id, string eventName, string text, JsonObject data, IReadOnlyList<string> recipients);

    /// <summary>As <see cref="SendEvent"/>, and also each refusal the mailbox gave (ah2-1153). A host that does not keep refusals reports none.</summary>
    EventSent SendEventWithRefusals(string cwd, string hierarchyDir, string id, string eventName, string text, JsonObject data, IReadOnlyList<string> recipients) =>
        new(SendEvent(cwd, hierarchyDir, id, eventName, text, data, recipients), []);
}

/// <summary>The addresses an event reached, and the mailbox's refusal of each recipient it refused.</summary>
public sealed record EventSent(IReadOnlyList<string> Reached, IReadOnlyList<EventRefusal> Refused);

/// <summary>One recipient the mailbox refused an event to, with the refusal's code and message.</summary>
public sealed record EventRefusal(string Address, string Code, string Message);
