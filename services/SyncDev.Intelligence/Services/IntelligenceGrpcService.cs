using Grpc.Core;
using SyncDev.Contracts.Intelligence.V1;

namespace SyncDev.Intelligence.Services;

public sealed class IntelligenceGrpcService : IntelligenceGrpc.IntelligenceGrpcBase
{
    public override Task Chat(
        CopilotChatRequest request,
        IServerStreamWriter<CopilotChatChunk> responseStream,
        ServerCallContext context) =>
        throw new RpcException(new Status(StatusCode.Unimplemented, "Copilot chat streaming will be implemented in Phase 5."));

    public override Task<EditorAssistResponse> Assist(EditorAssistRequest request, ServerCallContext context) =>
        throw new RpcException(new Status(StatusCode.Unimplemented, "Editor assist will be implemented in Phase 5."));

    public override Task<StartAiRunResponse> StartRun(StartAiRunRequest request, ServerCallContext context) =>
        throw new RpcException(new Status(StatusCode.Unimplemented, "Agent workflows will be implemented in Phase 7."));
}
