# Kaleido.Registry.Control.Grpc.Server

This project owns validation of gRPC capability publication sent to the central Registry authority. It accepts only a logical `grpc` route with implemented protobuf service/method bindings on Process and Queryable capabilities; it does not accept a network origin or HTTP route detail. The authority still requires a unique installed transport validator before it stores a publication.

`AddGrpcRegistryPublicationValidation()` explicitly installs the validator even when the authority uses an HTTP listener; transport validation is separate from the control-plane listener protocol. The package remains non-packable until #560 adds the central gRPC listener. Merely defining a valid gRPC binding or installing this validator does not make a service callable over gRPC. See [ADR 0059](../../../../docs/decisions/0059-grpc-wire-and-dual-transport-hosting.md).
