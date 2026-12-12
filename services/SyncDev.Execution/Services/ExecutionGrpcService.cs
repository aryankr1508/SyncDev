using Grpc.Core;
using SyncDev.Contracts.Execution.V1;

namespace SyncDev.Execution.Services;

public sealed class ExecutionGrpcService : ExecutionGrpc.ExecutionGrpcBase
{
    public override Task<RunCodeResponse> Run(RunCodeRequest request, ServerCallContext context) =>
        throw new RpcException(new Status(StatusCode.Unimplemented, "Execution runner will be implemented in Phase 2."));

    public override Task<EvaluateCodeResponse> Evaluate(EvaluateCodeRequest request, ServerCallContext context) =>
        throw new RpcException(new Status(StatusCode.Unimplemented, "Evaluation runner will be implemented in Phase 2."));
}
