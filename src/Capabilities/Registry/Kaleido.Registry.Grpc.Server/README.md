# Kaleido.Registry.Grpc.Server

This non-packable adapter maps the service-local Registry V1 `Read` RPC. It serves the same startup-cached, transport-neutral `RegistryDocument` as the HTTP local reader, serializing through the capability-owned typed protobuf mapper. It does not host the central Registry, register with an authority, choose a deployment VIP or map Process/Queryable operations.

`AddLocalRegistryGrpcServer(readerPolicy)` requires a host authorization policy restricted to trusted application readers; `MapKaleidoLocalRegistryGrpc()` applies it to the RPC. A matching revision returns `not_modified` without a document, and an unsupported V1 pin is refused. The installed gRPC route contributor advertises a logical gRPC route only if a Process/Queryable binding is actually present, never a VIP. Configured direct and central gRPC clients now exist, but caller-filtered general discovery and full credential/correlation parity remain before this adapter is packable.
