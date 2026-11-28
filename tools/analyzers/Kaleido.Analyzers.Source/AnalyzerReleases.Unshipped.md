### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-----------------------------
KAL0001 | Kaleido.Design | Warning | Static classes hold extension methods or stateless value mechanics, not behavior or state
KAL0002 | Kaleido.Design | Warning | Do not throw general BCL exception types
KAL0003 | Kaleido.Design | Warning | Do not use the null-forgiving operator
KAL0004 | Kaleido.Design | Error | Service-like types must not be static
KAL0005 | Kaleido.Design | Error | Do not new up DI-registered implementations
KAL0006 | Kaleido.Design | Error | No service locator — resolve via constructor injection
KAL0007 | Kaleido.Design | Error | Inject service abstractions, not concrete implementations
KAL0008 | Kaleido.Design | Error | Services must use constructor injection only
KAL0009 | Kaleido.Design | Error | Injected dependency fields must be readonly
KAL0010 | Kaleido.Design | Error | DI constructors must not perform work on injected dependencies
KAL0011 | Kaleido.Design | Error | Do not manually instantiate infrastructure dependencies
KAL0012 | Kaleido.Design | Error | Do not dispose container-owned dependencies
KAL0013 | Kaleido.Design | Error | Singleton registrations must not capture scoped services
KAL0014 | Kaleido.Layout | Error | Interface must live in the same file as its implementation
KAL0015 | Kaleido.Design | Warning | Public API members must not expose mutable collection types
KAL0016 | Kaleido.Design | Warning | Async methods must accept a CancellationToken, without a default value
KAL0017 | Kaleido.Design | Warning | Endpoint names must come from an *EndpointNames type
KAL0018 | Kaleido.Design | Warning | Catch-all that records observability must exclude OperationCanceledException
KAL0019 | Kaleido.Layout | Warning | A type with behavior must be declared in a file named after it
KAL0020 | Kaleido.Layout | Warning | Do not exclude a type with behavior from code coverage
KAL0021 | Kaleido.Design | Warning | A wall-clock read that decides behavior uses the injected TimeProvider
KAL0022 | Kaleido.Design | Warning | One try covering an effect and a later operation must not handle their failure as one
KAL0023 | Kaleido.Architecture | Error | Source assemblies must not use forbidden higher-layer or transport dependencies
KAL0024 | Kaleido.Architecture | Error | Foundation must not declare HTTP wire error and response contracts
