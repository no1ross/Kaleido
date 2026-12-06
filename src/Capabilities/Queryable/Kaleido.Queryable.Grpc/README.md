# Kaleido.Queryable.Grpc

This adapter contributes source and view `query` bindings to the service-local Registry using the capability-owned [`queryable.proto`](Protos/queryable.proto) generated in `Kaleido.Queryable.Grpc.Wire`. Its `AddQueryableGrpcBindings()` registration is explicit and must be paired with a matching installed gRPC server endpoint before a service advertises a query. It retains existing HTTP bindings and does not register a Queryable runtime, store or central Registry participant.

The package remains non-packable while the installed source/view server and outbound client complete authorization, correlation and package-consumer parity for #560. See [ADR 0059](../../../../docs/decisions/0059-grpc-wire-and-dual-transport-hosting.md).
