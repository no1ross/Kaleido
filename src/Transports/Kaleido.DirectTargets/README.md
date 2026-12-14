# Kaleido.DirectTargets

This lower client package owns the configured, version-pinned service target used by HTTP clients in direct mode. A deployment supplies an approved HTTP(S) origin for an exact service version; neither Registry publication nor a service instance invents a VIP. Startup reads the target's Registry with the host's app-only credential and holds its verified catalog in memory. Process and Queryable calls use that trusted origin and the published safe HTTP operation paths with the actual caller's credential. A failed read or call never selects another destination.
