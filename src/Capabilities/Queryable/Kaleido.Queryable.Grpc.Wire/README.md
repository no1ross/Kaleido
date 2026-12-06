# Kaleido.Queryable.Grpc.Wire

This non-packable Queryable-owned wire assembly generates the V1 protobuf messages and service descriptor from [`queryable.proto`](../Kaleido.Queryable.Grpc/Protos/queryable.proto). The separate generation assembly keeps generated protobuf implementation classes out of the handwritten Queryable adapter's unit-test fixture analyzer scope; the Queryable integration and independent Python interoperability tests verify their actual wire behavior. It contains no Queryable runtime or transport selection logic.
