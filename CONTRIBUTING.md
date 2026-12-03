# Contributing

Thanks for helping improve Magnetify.

## Development requirements

- .NET 10 SDK
- Jellyfin 12.4 or newer for integration testing
- Git

## Build and test

```bash
dotnet restore Magnetfy.slnx
dotnet build Magnetfy.slnx -c Release
dotnet test Magnetfy.slnx -c Release
```

## Pull requests

- Keep changes focused and include tests for parser, range and classification behavior.
- Do not add trackers, copyrighted sample media or private magnet URIs to test fixtures.
- Do not commit build outputs or user-specific configuration.
- Follow existing C# style: file-scoped namespaces, nullable reference types and `ConfigureAwait(false)` in library code.
- For AI-assisted changes, disclose the tool and have a human contributor review and understand every change.

## Security

Do not open a public issue for credentials, stream-token leaks or private server addresses. Contact the maintainers privately and include only redacted logs.
