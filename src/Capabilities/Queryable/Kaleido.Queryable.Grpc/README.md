# Kaleido.Queryable.Grpc

This adapter contributes source and view `query` bindings to the service-local Registry using the protobuf service and method defined by `Kaleido.Grpc`. Its `AddQueryableGrpcBindings()` registration is explicit and must be paired with a matching installed gRPC server endpoint before a service advertises a query. It retains existing HTTP bindings and does not register a Queryable runtime, store or central Registry participant.

The package is currently non-packable while the gRPC server/client implementation for #560 is under construction. See [ADR 0059](../../../../docs/decisions/0059-grpc-wire-and-dual-transport-hosting.md).
