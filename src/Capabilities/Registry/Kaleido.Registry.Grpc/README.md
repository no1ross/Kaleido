# Kaleido.Registry.Grpc

This adapter translates the complete, dependency-free Registry V1 data model to and from typed protobuf messages. Its package publishes `proto/registry.proto` for independently generated clients; the wire model contains no service instance URL or managed-router VIP. The local app-only reader, separately mapped caller-filtered discovery service, central authority and direct/central clients consume this mapping; none is implicitly installed by this wire project. See [ADR 0059](../../../../docs/decisions/0059-grpc-wire-and-dual-transport-hosting.md).
