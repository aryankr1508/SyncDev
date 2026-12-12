using Grpc.Core;
using SyncDev.Contracts.Knowledge.V1;

namespace SyncDev.Knowledge.Services;

public sealed class KnowledgeGrpcService : KnowledgeGrpc.KnowledgeGrpcBase
{
    public override Task<KnowledgeSearchResponse> Search(KnowledgeSearchRequest request, ServerCallContext context) =>
        throw new RpcException(new Status(StatusCode.Unimplemented, "Hybrid RAG search will be implemented in Phase 6."));
}
