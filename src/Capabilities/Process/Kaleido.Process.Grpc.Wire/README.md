# Kaleido.Process.Grpc.Wire

This non-packable Process-owned wire assembly generates the V1 protobuf execution, state, information-request and result messages from [`process.proto`](../Kaleido.Process.Grpc/Protos/process.proto). Fixed Process fields have typed protobuf messages; only application-defined step input and result values are encoded as bounded JSON bytes. The neutral Process runtime and client contracts do not reference this project. The wire remains under construction until a production Process gRPC server/client and non-.NET interoperability tests prove parity.
