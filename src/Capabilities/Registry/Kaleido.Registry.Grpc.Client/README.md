# Kaleido.Registry.Grpc.Client

This non-packable direct client reads one exact service version's local Registry V1 document from a host-configured gRPC channel. The caller chooses and owns that trusted channel, including the destination and app-only credentials. Neither the document nor this client supplies a VIP, changes the target or joins a central authority. The client pins V1, verifies the service/version and logical route, and sends a conditional revision on subsequent reads.

Composed direct-target configuration, neutral target resolution, caller-filtered discovery and central Registry participation are separate work before the client can ship. See [ADR 0059](../../../../docs/decisions/0059-grpc-wire-and-dual-transport-hosting.md).
