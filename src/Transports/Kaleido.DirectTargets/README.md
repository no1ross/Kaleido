# Kaleido.DirectTargets

This lower client package owns the configured, version-pinned service target shared by HTTP and gRPC clients in direct mode. A deployment supplies approved origins without claiming the server's protocol; neither Registry publication nor a service instance invents a VIP. The explicitly registered client adapter decides whether to call HTTP or gRPC and checks its matching published binding. Transport adapters own their HTTP requests, gRPC channels, credentials and error mapping separately; a failed call never switches protocols.
