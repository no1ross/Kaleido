# Kaleido.Registry.Grpc.Server

This non-packable adapter maps the service-local Registry V1 `Read` RPC. It serves the same startup-cached, transport-neutral `RegistryDocument` as the HTTP local reader, serializing through the capability-owned typed protobuf mapper. It does not host the central Registry, register with an authority, choose a deployment VIP or map Process/Queryable operations.

`AddLocalRegistryGrpcServer(readerPolicy)` requires a host authorization policy restricted to trusted application readers; `MapKaleidoLocalRegistryGrpc()` applies it to the RPC. A matching revision returns `not_modified` without a document, and an unsupported V1 pin is refused. Caller-filtered general discovery and the production direct gRPC client still need implementation before this adapter is packable.
