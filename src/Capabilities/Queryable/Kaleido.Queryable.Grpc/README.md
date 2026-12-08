# Kaleido.Queryable.Grpc

This adapter contributes source and view `query` bindings to the service-local Registry using the capability-owned [`queryable.proto`](Protos/queryable.proto) generated in `Kaleido.Queryable.Grpc.Wire`. Its `AddQueryableGrpcBindings()` registration is explicit and must be paired with a matching installed gRPC server endpoint before a service advertises a query. It retains existing HTTP bindings and does not register a Queryable runtime, store or central Registry participant.

The package publishes `proto/queryable.proto` for non-.NET clients; signed caller/correlation, source/view authorization, independent Python TLS/ALPN and a clean gRPC package-only consumer protect its release boundary. See [ADR 0059](../../../../docs/decisions/0059-grpc-wire-and-dual-transport-hosting.md).
