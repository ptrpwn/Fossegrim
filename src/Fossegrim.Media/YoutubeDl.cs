// TS3AudioBot - An advanced Musicbot for Teamspeak 3
// Copyright (C) 2017  TS3AudioBot contributors
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the Open Software License v. 3.0
//
// You should have received a copy of the Open Software License along with this
// program. If not, see <https://opensource.org/licenses/OSL-3.0>.

using System.Globalization;
using System.Text.Json;
using Fossegrim.Core.Media;
using Fossegrim.Media.Processes;

namespace Fossegrim.Media;

/// <summary>
/// Runs yt-dlp and reads what it answers. yt-dlp never reads a configuration file, and the link or search term always
/// comes after <c>--</c>, so that it is never taken for an option.
/// </summary>
internal sealed class YoutubeDl(IProcessRunner runner, MediaTools tools)
{
	public static readonly ProcessLimits TrackLimits = new(TimeSpan.FromSeconds(30), 16 * 1024 * 1024, 64 * 1024);

	/// <summary>A playlist only lists its videos, but YouTube hands them out a hundred at a time.</summary>
	public static readonly ProcessLimits PlaylistLimits = TrackLimits with { Timeout = TimeSpan.FromSeconds(120) };

	private static readonly string[] Options = ["--ignore-config", "--no-warnings", "--no-playlist"];
	private static readonly string[] AudioFormat = ["--format", "bestaudio/best"];

	// Lists the videos of a playlist with title and duration, without looking up each of them.
	private const string FlatPlaylist = "--flat-playlist";

	/// <summary>What yt-dlp knows about one video, with the address of the best audio stream in <see cref="JsonYtdlDump.url"/>.</summary>
	public Task<JsonYtdlDump> GetAudioStream(string link, CancellationToken cancellationToken) =>
		Run([.. Options, .. AudioFormat, "--dump-single-json", "--", link], TrackLimits, cancellationToken);

	/// <summary>The first results of a search on YouTube, in <see cref="JsonYtdlDump.entries"/>.</summary>
	public Task<JsonYtdlDump> Search(string term, int maxItems, CancellationToken cancellationToken) =>
		Run([.. Options, FlatPlaylist, "--dump-single-json", "--", $"ytsearch{maxItems}:{term}"], TrackLimits, cancellationToken);

	/// <summary>The first videos of a playlist in <see cref="JsonYtdlDump.entries"/>, or one video, if the link is one.</summary>
	public Task<JsonYtdlDump> GetPlaylist(string link, int maxItems, CancellationToken cancellationToken) =>
		Run([.. Options, FlatPlaylist, "--playlist-end", maxItems.ToString(CultureInfo.InvariantCulture), "--dump-single-json", "--", link],
			PlaylistLimits, cancellationToken);

	private async Task<JsonYtdlDump> Run(string[] arguments, ProcessLimits limits, CancellationToken cancellationToken)
	{
		await tools.UntilKnown(cancellationToken);
		var result = await runner.RunAsync(new ProcessRequest(tools.YtDlp, [.. tools.YtDlpOptions, .. arguments]), limits, cancellationToken);
		if (result.ExitCode != 0)
			throw Failure(result.Error);
		var response = ParseResponse<JsonYtdlDump>(result.Output);
		tools.ReportYtDlpWorked();
		return response;
	}

	public static T ParseResponse<T>(string? json) where T : notnull
	{
		if (string.IsNullOrWhiteSpace(json))
			throw new MediaException(MediaProblem.ToolFailed, "yt-dlp gave no answer.");

		T? res;
		try
		{
			res = JsonSerializer.Deserialize<T>(json);
		}
		catch (JsonException ex)
		{
			throw new MediaException(MediaProblem.ToolFailed, "yt-dlp gave an answer that cannot be read.", ex);
		}
		return res ?? throw new MediaException(MediaProblem.ToolFailed, "yt-dlp gave no answer.");
	}

	private MediaException Failure(string error)
	{
		if (!YtDlpErrors.MeanTooOld(error))
			return ErrorOf(error);
		tools.ReportYtDlpTooOld();
		return new MediaException(MediaProblem.ToolTooOld, "yt-dlp is too old for YouTube.");
	}

	/// <summary>The last error yt-dlp printed, without its prefix: "ERROR: [youtube] id: This video is unavailable".</summary>
	private static MediaException ErrorOf(string error)
	{
		var line = error.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
			.LastOrDefault(line => line.StartsWith("ERROR:", StringComparison.Ordinal));
		if (line is null)
			return new MediaException(MediaProblem.ToolFailed, NoError);
		var message = line["ERROR:".Length..].Trim();
		if (message.StartsWith('[') && message.IndexOf("]", StringComparison.Ordinal) is var end and > 0)
		{
			message = message[(end + 1)..].Trim();
			var colon = message.IndexOf(": ", StringComparison.Ordinal);
			if (colon >= 0)
				message = message[(colon + 2)..];
		}
		return message.Length == 0
			? new MediaException(MediaProblem.ToolFailed, NoError)
			: new MediaException(MediaProblem.Unavailable, message);
	}

	private const string NoError = "yt-dlp could not find the video.";
}

#pragma warning disable IDE1006
internal sealed class JsonYtdlDump
{
	public string? title { get; set; }
	/// <summary>The title of the song, if YouTube knows which one the video is.</summary>
	public string? track { get; set; }
	/// <summary>Who performs it, if YouTube knows the song; the main artist first. Not in the entries of a playlist.</summary>
	public List<string?>? artists { get; set; }
	public string? channel { get; set; }
	public float? duration { get; set; }
	public string? id { get; set; }
	public string? webpage_url { get; set; }
	/// <summary>The address of the stream of the chosen format; for an entry of a playlist, the page of the video.</summary>
	public string? url { get; set; }
	/// <summary><c>playlist</c> for searches and playlists, which have <see cref="entries"/>.</summary>
	public string? _type { get; set; }
	public List<JsonYtdlDump?>? entries { get; set; }
}
#pragma warning restore IDE1006
