<div align="center">
  <img src="assets/banner.png" alt="Magnetify banner" width="100%">
  <br>
  <img src="assets/logo.png" alt="Magnetify logo" width="128">

# Magnetify

**Magnet links in. Movies and anime out.**

A Jellyfin 12 plugin that turns BitTorrent magnet links into native Movies and Shows library entries, streams requested pieces on demand, and automatically limits cached disk usage.

[![Build](https://github.com/wemre3131/Magentify/actions/workflows/build.yaml/badge.svg)](https://github.com/wemre3131/Magentify/actions/workflows/build.yaml)
[![Tests](https://github.com/wemre3131/Magentify/actions/workflows/test.yaml/badge.svg)](https://github.com/wemre3131/Magentify/actions/workflows/test.yaml)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![Jellyfin](https://img.shields.io/badge/Jellyfin-12.4%2B-00A4DC.svg)](https://jellyfin.org)

</div>

> [!WARNING]
> Magnetify is a general-purpose BitTorrent streaming component. It does not provide, index or host media. Only add torrents and magnet links that you are legally allowed to use. Torrent traffic reveals your network address to peers.

## Features

- Add magnet links from the Jellyfin dashboard
- Automatically classify movies, season packs and anime batches
- Create native Jellyfin **Movies** and **Shows** libraries
- HTTP range streaming for media players and Jellyfin probing/transcoding
- On-demand piece downloads with sparse/partial torrent files
- DHT, tracker and peer support through MonoTorrent
- Configurable cache size, cache age and idle-stream timeout
- Pin an entry or enable full downloading for an offline cache
- Embedded `.nfo` metadata and external subtitle sidecar copying
- Tokenized stream URLs; no Jellyfin account token is exposed in `.strm` files
- Background metadata retries and scheduled cache cleanup

## How it works

```mermaid
flowchart LR
    M[Magnet link] --> E[MonoTorrent engine]
    E --> F[Resolve video files]
    F --> L[Write .strm and .nfo files]
    L --> J[Jellyfin library scanner]
    J --> P[HTTP range request]
    P --> E
    E -->|Requested pieces only| C[Partial/sparse cache]
    C -->|Age or size limit| X[LRU eviction]
```

A `.strm` entry points Jellyfin at a token-protected Magnetify endpoint. MonoTorrent downloads pieces as Jellyfin seeks or plays; downloaded pieces remain until the cache age or size policy removes the entry.

## Requirements

- Jellyfin 12.4 or newer
- .NET 10 runtime supplied by that Jellyfin build
- Writable library and cache folders
- Network access to trackers, DHT and peers
- Public HTTPS or HTTP URL for playback outside the Jellyfin server host

## Installation

### Download a release

1. Download the latest plugin archive from **Releases**.
2. Stop Jellyfin.
3. Extract it to:
   - Linux: `/var/lib/jellyfin/plugins/Magnetify_1.0.0/`
   - Windows: `%ProgramData%\Jellyfin\Server\plugins\Magnetify_1.0.0\`
   - Docker: mount the plugin directory inside `/config/plugins/Magnetify_1.0.0/`
4. Restart Jellyfin.
5. Open **Dashboard → Plugins → Magnetify**.

### Build from source

```bash
dotnet restore Magnetfy.slnx
dotnet build Magnetfy.slnx -c Release
dotnet test Magnetfy.slnx -c Release
```

Copy `src/Jellyfin.Plugin.Magnetify/bin/Release/net10.0/Jellyfin.Plugin.Magnetify.dll` and the MonoTorrent runtime assemblies into a Jellyfin plugin directory.

## First setup

1. Set **Library root** to a writable folder, for example `/srv/media/Magnetify`.
2. Set **Public Jellyfin URL** to the address used to reach Jellyfin, for example `https://jellyfin.example.com`.
3. Save settings.
4. Click **Create libraries** once.
5. Add a magnet link and choose `Auto`, `Movie`, or `Series`.

The plugin creates:

```text
<Library root>/Movies/
<Library root>/Shows/
```

You can also add these folders as Jellyfin libraries manually; `Create libraries` does this automatically.

## Movie and series naming

Magnetify recognises common release formats, including:

- `Movie.Name.2024.1080p.WEB-DL.mkv`
- `Show.Name.S02E05.1080p.mkv`
- `Show Name - 12 (1080p).mkv`
- `Show.Name.2x05.mkv`
- `CD1`, `CD2`, `Disc1`, `Part1`, and `Part2`

Series entries are written beneath:

```text
Shows/<Series Name>/Season 01/<Series Name> - S01E01 - Episode Title.strm
```

## Disk-space behavior

Magnetify uses MonoTorrent's partial-file mode and a sparse cache. A 20 GB movie file does not consume 20 GB unless the corresponding pieces are downloaded.

The default cache policy:

- 20 GB soft limit
- 72-hour age limit
- 20-minute idle stream session timeout
- Pinned and downloaded-all entries are retained

Running the **Evict cache** action immediately removes eligible cached entries. The scheduled cache task performs the same cleanup every 30 minutes.

## Public URL

The public URL is written into every `.strm` file. Jellyfin, Jellyfin apps and `ffprobe` must all be able to reach it.

Do not leave it at `127.0.0.1` unless every client runs on the Jellyfin server and direct remote playback is not needed.

Recommended reverse-proxy location:

```text
https://jellyfin.example.com/Magnetify/Stream/<token>/<fileIndex>
```

The stream token is random per magnet entry. Management endpoints remain administrator-only; the stream endpoint is intentionally anonymous so Jellyfin media probing can access it.

## Troubleshooting

| Problem | Check |
|---|---|
| Metadata stays `Awaiting Metadata` | DHT, trackers, network ports and peer connectivity |
| Jellyfin does not display entries | Library root permissions, refresh scan, and the **Create libraries** action |
| Remote playback fails | Set **Public Jellyfin URL** to a URL reachable outside the server |
| Streaming stalls | Peer availability, download speed limit, firewall and listen port |
| Cache is larger than expected | Requested pieces remain until eviction; use **Evict cache** |
| Subtitle sidecars do not appear | The torrent must contain matched external subtitle files and the sidecar option must be enabled |

## Project structure

```text
src/Jellyfin.Plugin.Magnetify/  Plugin implementation
  Api/                          Jellyfin REST controllers and DTOs
  Configuration/                Plugin settings and dashboard page
  Core/                         Torrent engine, cache, library writer and parser
  Models/                       Entry and file models
  Tasks/                        Jellyfin scheduled tasks
assets/                         Logo, banner and social preview
 tests/Jellyfin.Plugin.Magnetify.Tests/  Unit tests
```

## Legal and safety

- This project has no built-in tracker search or public torrent catalog.
- It does not bypass Jellyfin authentication for management operations.
- Torrent participants can see the server's public IP address.
- Use a VPN or firewall policy if your network policy requires one.
- The project is GPL-3.0 licensed and provided without warranty.

## Credits

- [Jellyfin](https://jellyfin.org)
- [MonoTorrent](https://github.com/alanmcgovern/monotorrent)

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Please do not submit magnet URIs or copyrighted filenames containing private information in issues or pull requests.

## Add the custom Jellyfin repository

After the GitHub release and `manifest.json` are published, add this repository URL in Jellyfin:

```text
https://raw.githubusercontent.com/wemre3131/Magentify/main/manifest.json
```

In Jellyfin:

1. Open **Dashboard → Plugins → Repositories**.
2. Click **New repository**.
3. Enter **Magnetify** as the name.
4. Enter the repository URL above.
5. Click **Save**.
6. Open the plugin catalog and install or update **Magnetify**.

A repository URL points to `manifest.json`; the archive itself is downloaded from the GitHub Release linked by that manifest.
