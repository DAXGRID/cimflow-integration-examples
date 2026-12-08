# CimFlow integration examples

`CimFlow.Example` is a small command line tool that uploads a file to CimFlow, waits for it to be processed and downloads the results.

> [!IMPORTANT]
> This project is for demonstration purposes only. It shows how an integration with CimFlow can be built, and is not a CLI tool that is supported by DAX.

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download)

## Build

```sh
dotnet publish src/CimFlow.Example -c Release -o publish
```

This produces the executable `publish/CimFlow.Example` (`CimFlow.Example.exe` on Windows).

## Usage

```sh
./publish/CimFlow.Example \
  --url https://test.cimflow.example \
  --username <username> \
  --password <password> \
  --output-dir output \
  [--timeout-minutes 10] \
  [--no-unique-name] \
  equipment.zip
```

By default the file is uploaded under a unique name (e.g. `equipment_10122026_1796897950.zip`), since uploading with an existing name overwrites the old file. Pass `--no-unique-name` to upload it under its own name instead. On success, two files are downloaded to `--output-dir`:

- `<name>_output.zip`: the processed data
- `<name>_quality_assesment.zip`: metrics and validation errors

The tool exits with `0` on success and `1` on failure, processing error or timeout (default 10 minutes).

You can also run it without publishing:

```sh
dotnet run --project src/CimFlow.Example -- --url ... <file>
```
