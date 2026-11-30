# Getting help

Kaleido is a pre-1.0 preview maintained on a best-effort basis; there is no paid or guaranteed
support ([versioning and support](../docs/VERSIONING.md)).

- **Read first:** the [README](../README.md), [architecture map](../docs/architecture/README.md) and the README of the
  package you use (each lists its types and configuration).
- **Questions and ideas:** open an [issue](https://github.com/no1ross/Kaleido/issues/new/choose).
  Say which packages and preview version you use, and include a minimal host if you can.
- **Bugs:** use the bug report form; include the error code (`pro_*`, `qry_*`, `mcp_*`, ...), which
  is stable and listed in [ERROR_CODES.md](../docs/ERROR_CODES.md).
- **Security problems:** never in an issue; follow [SECURITY.md](./SECURITY.md).

## Independent Registry and router implementations

Kaleido publishes OSS wire contracts so others may build interoperable infrastructure. Those deployments are operated, secured and supported by their own providers; Kaleido's best-effort preview support does not operate or certify them. Kaleido SDK defects are still welcome as bugs with a minimal reproduction. The existing [Apache 2.0 license](../LICENSE) supplies the OSS warranty and liability terms; this note adds no new license restrictions.

**Runtimes.** Kaleido's runtime packages require `net10.0` and a supported .NET 10 or later runtime. .NET 8 and .NET 9 reached end of support on 10 November 2026. Services upgrading from earlier Kaleido previews must retarget and deploy a supported runtime and review ASP.NET Core/EF Core behavior ([support window](../docs/VERSIONING.md#support-window)).
