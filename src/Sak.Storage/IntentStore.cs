using Sak.Core.Ipc;

namespace Sak.Storage;

/// <summary>Намерения агентов (AGT-04) в базе.</summary>
public sealed class IntentStore(SakDatabase database)
{
    public void Add(IntentArgs intent, Guid? sessionId)
    {
        ArgumentNullException.ThrowIfNull(intent);
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Intents (session_id, time, agent, tool, summary, phase, details, decision)
            VALUES ($session, $time, $agent, $tool, $summary, $phase, $details, $decision);
            """;
        command.Parameters.AddWithValue("$session", DbTime.Null(sessionId?.ToString()));
        command.Parameters.AddWithValue("$time", DbTime.ToDb(intent.TimeUtc));
        command.Parameters.AddWithValue("$agent", intent.Agent);
        command.Parameters.AddWithValue("$tool", intent.Tool);
        command.Parameters.AddWithValue("$summary", intent.Summary);
        command.Parameters.AddWithValue("$phase", intent.Phase);
        command.Parameters.AddWithValue("$details", DbTime.Null(intent.Details));
        command.Parameters.AddWithValue("$decision", DbTime.Null(intent.Decision));
        command.ExecuteNonQuery();
    }
}
