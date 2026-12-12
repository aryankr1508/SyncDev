namespace SyncDev.Messaging;

public static class TopicNames
{
    public const string RoomEventsV1 = "syncdev.room.events.v1";
    public const string ExecutionRequestsV1 = "syncdev.execution.requests.v1";
    public const string ExecutionResultsV1 = "syncdev.execution.results.v1";
    public const string AiRunEventsV1 = "syncdev.ai.run-events.v1";
    public const string KnowledgeIngestV1 = "syncdev.knowledge.ingest.v1";
    public const string KnowledgeIndexedV1 = "syncdev.knowledge.indexed.v1";

    public static string DeadLetter(string topic) => $"{topic}.dlq";
}
