# Kaleido.Process.Grpc

This adapter contributes Process `execute` bindings to the service-local Registry using the protobuf service and method defined by `Kaleido.Grpc`. Its `AddProcessGrpcBindings()` registration is explicit and must be paired with a matching installed gRPC server endpoint before a service advertises the operation. It retains existing HTTP bindings and does not add a Process runtime, store or central Registry participant.

The package is currently non-packable while the gRPC server/client implementation for #560 is under construction. State reads and caller-safe execution are not advertised as gRPC operations until their corresponding methods are mapped and verified. See [ADR 0059](../../../../docs/decisions/0059-grpc-wire-and-dual-transport-hosting.md).
