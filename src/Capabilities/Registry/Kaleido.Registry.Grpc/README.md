# Kaleido.Registry.Grpc

This non-packable adapter translates the complete, dependency-free Registry V1 data model to and from typed protobuf messages. Its wire model contains no service instance URL or managed-router VIP. The local Registry gRPC server and direct client consume this mapping; neither is installed by this wire project. See [ADR 0059](../../../../docs/decisions/0059-grpc-wire-and-dual-transport-hosting.md).
