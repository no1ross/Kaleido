# Kaleido.Grpc

This non-packable shared transport package now owns only gRPC request/correlation and deployment-routing metadata names. Target service/version keys are routing hints, never caller authorization or a destination origin. Process, Queryable and Registry each own their protobuf messages and service definitions in their capability projects, and the separate `Kaleido.Grpc.Client` package owns outbound caller/service credential mechanics. `Kaleido.Grpc` does not install endpoints or infer a VIP; explicit capability adapters use these same metadata names without referring to HTTP project headers.

The real dual HTTP/1.1 + gRPC/HTTP2 TLS/ALPN and independent Python interop tests live in `tests/Transports/Grpc/Kaleido.Grpc.FunctionalTests`. Production TLS certificates and router VIPs are deployment responsibilities, never published by a service.
