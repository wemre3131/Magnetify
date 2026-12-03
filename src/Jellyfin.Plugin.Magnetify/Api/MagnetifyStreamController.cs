using System.Buffers;
using Jellyfin.Plugin.Magnetify.Core;
using Jellyfin.Plugin.Magnetify.Models;
using MediaBrowser.Model.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Magnetify.Api;

/// <summary>
/// Anonymous, token-protected streaming endpoint referenced by the generated
/// <c>.strm</c> files. Jellyfin clients fetch this URL directly, so it cannot use
/// the normal Jellyfin user authentication flow.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("Magnetify/Stream")]
[Tags("Magnetify")]
public sealed class MagnetifyStreamController : ControllerBase
{
    private const int BufferSize = 128 * 1024;

    private readonly MagnetStore _store;
    private readonly MagnetEngine _engine;
    private readonly ILogger<MagnetifyStreamController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MagnetifyStreamController"/> class.
    /// </summary>
    /// <param name="store">The magnet store.</param>
    /// <param name="engine">The torrent engine.</param>
    /// <param name="logger">The logger.</param>
    public MagnetifyStreamController(
        MagnetStore store,
        MagnetEngine engine,
        ILogger<MagnetifyStreamController> logger)
    {
        _store = store;
        _engine = engine;
        _logger = logger;
    }

    /// <summary>
    /// Streams one video file from a resolved magnet entry.
    /// </summary>
    /// <param name="token">The entry's secret stream token.</param>
    /// <param name="fileIndex">The torrent file index.</param>
    /// <param name="cancellationToken">The request cancellation token.</param>
    /// <returns>An empty result after the response has been written.</returns>
    [HttpGet("{token}/{fileIndex:int}")]
    [HttpHead("{token}/{fileIndex:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status416RangeNotSatisfiable)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetStream(
        string token,
        int fileIndex,
        CancellationToken cancellationToken)
    {
        var entry = await _store.FindByTokenAsync(token, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return NotFound();
        }

        var file = entry.Files.FirstOrDefault(candidate =>
            candidate.Index == fileIndex && candidate.Role == EntryFileRole.Video);
        if (file is null)
        {
            return entry.Status == EntryStatus.Ready ? NotFound() : MetadataUnavailable();
        }

        Stream? stream = null;
        try
        {
            stream = await _engine.OpenStreamAsync(entry, file, cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return NotFound();
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogInformation(
                "Magnetify could not stream {InfoHash} yet: {Message}",
                entry.InfoHash,
                ex.Message);
            return MetadataUnavailable();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }

        try
        {
            var length = stream.Length;
            if (length == 0)
            {
                Response.StatusCode = StatusCodes.Status200OK;
                Response.ContentType = MimeTypes.GetMimeType(file.Path);
                Response.ContentLength = 0;
                Response.Headers["Accept-Ranges"] = "bytes";
                return new EmptyResult();
            }

            var selection = HttpRange.Parse(GetRangeHeader(), length);
            if (selection is null)
            {
                Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                Response.Headers["Content-Range"] = "bytes */" + length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return new EmptyResult();
            }

            var range = selection.Range;
            Response.StatusCode = selection.IsPartial
                ? StatusCodes.Status206PartialContent
                : StatusCodes.Status200OK;
            Response.ContentType = MimeTypes.GetMimeType(file.Path);
            Response.ContentLength = range.Length;
            Response.Headers["Accept-Ranges"] = "bytes";
            Response.Headers["Cache-Control"] = "private, max-age=0, no-cache";

            if (selection.IsPartial)
            {
                Response.Headers["Content-Range"] = string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"bytes {range.Start}-{range.End}/{length}");
            }

            if (HttpMethods.IsHead(Request.Method))
            {
                return new EmptyResult();
            }

            await CopyRangeAsync(stream, range, cancellationToken).ConfigureAwait(false);
            return new EmptyResult();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The player navigated away or the connection was dropped.
            return new EmptyResult();
        }
        catch (Exception ex) when (!Response.HasStarted)
        {
            _logger.LogWarning(ex, "Magnetify could not stream {Path} from {InfoHash}.", file.Path, entry.InfoHash);
            Response.Clear();
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "The stream is not available yet." });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Magnetify stream for {InfoHash} ended early.", entry.InfoHash);
            return new EmptyResult();
        }
        finally
        {
            if (stream is not null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private string? GetRangeHeader()
        => Request.Headers.TryGetValue("Range", out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.ToString()
            : null;

    private static ObjectResult MetadataUnavailable()
        => new(new { error = "The torrent metadata is not available yet." })
        {
            StatusCode = StatusCodes.Status503ServiceUnavailable
        };

    private async Task CopyRangeAsync(Stream stream, ByteRange range, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            stream.Position = range.Start;
            var remaining = range.Length;

            while (remaining > 0)
            {
                var wanted = (int)Math.Min(buffer.Length, remaining);
                var read = await stream.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await Response.Body.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                remaining -= read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
