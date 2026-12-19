using Fossegrim.Core.Media;

namespace Fossegrim.Core.Bots;

/// <summary>Use cases around bots. Checks here who may do what.</summary>
public sealed class BotService(BotManager manager, IVoiceIdentities identities)
{
	public Result<IReadOnlyList<BotState>> List(Requester by) =>
		by.IsAtLeast(RequesterRole.Operator) ? manager.All.Select(bot => bot.State).ToList() : Refusal.Forbidden;

	/// <summary>Anyone may know it, since it says nothing about any of the bots.</summary>
	public BotCount Count()
	{
		var states = manager.All.Select(bot => bot.State.Connection.State).ToList();
		return new BotCount(states.Count, states.Count(state => state == ConnectionState.Connected));
	}

	/// <summary>Creates a bot with a new identity. It is not connected yet.</summary>
	public Result<BotState> Create(BotSettings settings, PasswordChanges passwords, Requester by)
	{
		if (!by.IsAtLeast(RequesterRole.Admin))
			return Refusal.Forbidden;
		return Validate(settings, passwords).Then<BotState>(valid =>
		{
			var secrets = new BotSecrets(identities.Create(), null, null).With(passwords);
			return manager.Create(new BotConfiguration(valid, secrets, ChatRoles.Default)).State;
		});
	}

	/// <summary>
	/// Takes the bot off its server and stops it, then forgets it with its identity and passwords. Waits until it has left.
	/// </summary>
	/// <returns>The state of the bot when it was deleted.</returns>
	public Task<Result<BotState>> Delete(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Admin).Then<BotState>(async bot =>
			await manager.Delete(bot) ? bot.State : Refusal.BotNotFound);

	public Result<BotState> State(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Operator).Then<BotState>(bot => bot.State);

	/// <summary>Whether the requester may follow the changes of the bot: whoever may see its state.</summary>
	public Result<BotState> Watch(Guid id, Requester by) => State(id, by);

	public Task<Result<BotState>> Connect(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Admin).Then(bot => bot.Connect());

	public Task<Result<BotState>> Disconnect(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Admin).Then(bot => bot.Disconnect());

	/// <summary>
	/// Adds a link or search term to the queue at once, and resolves it beside. The item is played once it is resolved and
	/// its turn has come. A playlist puts its tracks in place of the item, up to the playlist limit. Listeners may only
	/// add at the end; when nothing plays and nothing waits, that is the same as playing it now.
	/// </summary>
	/// <param name="origin">Where to answer in chat; <c>null</c> for a request that did not come by chat.</param>
	/// <returns>The ID of the new item.</returns>
	public Task<Result<Guid>> Enqueue(Guid id, string query, Placement placement, Requester by, ChatOrigin? origin = null) =>
		Enqueuing(id, by).Then(bot =>
			placement == Placement.Last || by.IsAtLeast(RequesterRole.DJ) ? bot.Enqueue(query, placement, by, origin)
			: bot.State is { Player.State: PlayerState.Idle, Queue.IsEmpty: true } ? bot.Enqueue(query, Placement.Last, by, origin)
			: Task.FromResult<Result<Guid>>(Refusal.MayOnlyAdd));

	/// <summary>Searches for tracks without adding any, for whoever may add one of them afterwards.</summary>
	public Task<Result<IReadOnlyList<TrackInfo>>> Search(Guid id, string term, int maxItems, Requester by) =>
		Enqueuing(id, by).Then(bot => bot.Search(term, maxItems));

	/// <summary>Why the requester may not add anything to the queue; <c>null</c> when it may.</summary>
	public Refusal? MayEnqueue(Guid id, Requester by) => Enqueuing(id, by) is Result<Bot>.Refused(var reason) ? reason : null;

	/// <summary>Why the requester may not control the player or the queue; <c>null</c> if they may.</summary>
	/// <param name="minimum">The role that what they want takes.</param>
	public Refusal? MayControl(Guid id, RequesterRole minimum, Requester by) =>
		Find(id, by, minimum) is Result<Bot>.Refused(var reason) ? reason : null;

	/// <summary>The last played tracks, newest first. Anyone who may listen may know them.</summary>
	public Result<IReadOnlyList<HistoryEntry>> History(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Listener, control: false).Then<IReadOnlyList<HistoryEntry>>(bot =>
			new Result<IReadOnlyList<HistoryEntry>>.Ok(bot.History));

	/// <summary>What plays and what follows. Anyone who may listen may know it.</summary>
	public Result<PlaybackView> Playback(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Listener, control: false).Then<PlaybackView>(bot => new PlaybackView(bot.State.Player, bot.State.Queue));

	/// <summary>How the bot is doing. Anyone who may listen may know it.</summary>
	public Result<BotStatus> Status(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Listener, control: false).Then<BotStatus>(bot =>
		{
			var state = bot.State;
			return new BotStatus(state.Connection, bot.Ping, new PlaybackView(state.Player, state.Queue));
		});

	/// <summary>Resumes what is paused; when nothing plays, plays again what was stopped, or else starts the queue.</summary>
	public Task<Result<PlayerView>> Play(Guid id, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.Play());

	/// <summary>Holds the current item where it is.</summary>
	public Task<Result<PlayerView>> Pause(Guid id, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.Pause());

	/// <summary>Ends the current item and keeps the queue. Nothing plays until someone plays or adds something.</summary>
	public Task<Result<PlayerView>> Stop(Guid id, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.StopPlayer());

	/// <summary>
	/// Takes an item out of the queue. When it is the current item, the next one plays. Listeners may only remove what
	/// they asked for.
	/// </summary>
	/// <returns>The item as it was removed.</returns>
	public Task<Result<QueueItem>> Remove(Guid id, Guid item, Requester by) =>
		Find(id, by, RequesterRole.Listener).Then(bot => bot.Remove(item, OwnItemsOnly(by)));

	/// <summary>
	/// Like <see cref="Remove"/>, for the item at a place in the queue as it is when the request arrives: from 1 for the item
	/// that plays next. Any other number is not found.
	/// </summary>
	public Task<Result<QueueItem>> RemoveAt(Guid id, int number, Requester by) =>
		Find(id, by, RequesterRole.Listener).Then(bot => At(bot, number).Then(item => bot.Remove(item.Id, OwnItemsOnly(by))));

	/// <summary>Puts an item of the queue at another place.</summary>
	/// <param name="position">From 0 for the item that plays next; beyond the end for the last place.</param>
	/// <returns>The item that was moved.</returns>
	public Task<Result<QueueItem>> Move(Guid id, Guid item, int position, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.Move(item, position));

	/// <summary>Like <see cref="Move"/>, for the item at a place in the queue as <see cref="RemoveAt"/> counts them.</summary>
	/// <param name="to">From 1 for the item that plays next.</param>
	public Task<Result<QueueItem>> MoveAt(Guid id, int number, int to, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => At(bot, number).Then(item => bot.Move(item.Id, to - 1)));

	/// <summary>Plays an item of the queue now. The current one counts as played, and the others stay where they are.</summary>
	/// <returns>The item that plays.</returns>
	public Task<Result<QueueItem>> Jump(Guid id, Guid item, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.Jump(item));

	/// <summary>Like <see cref="Jump"/>, for the item at a place in the queue as <see cref="RemoveAt"/> counts them.</summary>
	public Task<Result<QueueItem>> JumpAt(Guid id, int number, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => At(bot, number).Then(item => bot.Jump(item.Id)));

	/// <summary>Puts the queue into a random order.</summary>
	/// <returns>How many items it has.</returns>
	public Task<Result<int>> Shuffle(Guid id, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.Shuffle());

	/// <summary>Empties the queue. The current item plays on.</summary>
	/// <returns>How many items were removed.</returns>
	public Task<Result<int>> Clear(Guid id, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.Clear());

	public Task<Result<PlayerView>> SetRepeat(Guid id, RepeatMode mode, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.SetRepeat(mode));

	/// <summary>
	/// Goes on at another position of the current item, from 0 to its end. What is paused stays paused there.
	/// </summary>
	/// <param name="current">The item the requester saw playing; when another one plays by now, nothing changes.</param>
	public Task<Result<PlayerView>> Seek(Guid id, Guid current, TimeSpan position, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.Seek(current, position));

	/// <summary>
	/// Like <see cref="Seek"/>, for what plays when the request arrives. Going back further than the start goes to the
	/// start, and going on further than the end goes to the end.
	/// </summary>
	/// <param name="by">How far to go on, or back when negative; from the start when <paramref name="fromStart"/>.</param>
	public Task<Result<PlayerView>> SeekCurrent(Guid id, TimeSpan by, bool fromStart, Requester requester) =>
		Find(id, requester, RequesterRole.DJ).Then(bot =>
		{
			if (bot.State.Player is not { Current: { } current } player)
				return Task.FromResult<Result<PlayerView>>(Refusal.NothingPlaying);
			if (fromStart || current.Track?.Duration is not { } duration)
				return bot.Seek(current.Id, by);
			var position = player.Position + by;
			return bot.Seek(current.Id, position < TimeSpan.Zero ? TimeSpan.Zero : position > duration ? duration : position);
		});

	/// <summary>Makes it louder, or quieter when negative, as far as that goes.</summary>
	public Task<Result<PlayerView>> ChangeVolume(Guid id, int change, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot =>
			bot.SetVolume((int)Math.Clamp((long)bot.State.Player.Volume + change, 0, PlayerView.MaxVolume)));

	/// <param name="volume">From 0 to <see cref="PlayerView.MaxVolume"/>.</param>
	public Task<Result<PlayerView>> SetVolume(Guid id, int volume, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.SetVolume(volume));

	/// <summary>Plays the next item, also when paused. Listeners may only skip what they asked for.</summary>
	/// <param name="current">
	/// The item the requester saw playing; when something else plays by now, nothing is skipped. <c>null</c> when nothing
	/// played, which starts the queue.
	/// </param>
	public Task<Result<PlayerView>> Skip(Guid id, Guid? current, Requester by) =>
		Find(id, by, current is null ? RequesterRole.DJ : RequesterRole.Listener).Then(bot => bot.Skip(current, OwnItemsOnly(by)));

	/// <summary>
	/// Like <see cref="Skip"/>, for what plays when the request arrives, so that two such requests at once skip one track.
	/// </summary>
	/// <param name="count">How many items to go on by, from 1 for the next one. Those in between are skipped as well.</param>
	/// <returns>What was skipped; nothing when nothing played and the queue was started.</returns>
	public Task<Result<SkippedItems>> SkipCurrent(Guid id, Requester by, int count = 1) =>
		Find(id, by, RequesterRole.Listener).Then(async bot =>
		{
			var (player, queue) = (bot.State.Player, bot.State.Queue);
			if (player.Current is null && !by.IsAtLeast(RequesterRole.DJ))
				return Refusal.Forbidden;
			var between = queue.Take(count - 1);
			return (await bot.Skip(player.Current?.Id, OwnItemsOnly(by), count)).Then<SkippedItems>(_ =>
				new SkippedItems(player.Current is { } current ? [current, .. between] : [.. between]));
		});

	/// <summary>Plays the item again that played before the current one, which plays after it.</summary>
	/// <returns>The player; its current item is the one that played before, unless the bot is not connected.</returns>
	public Task<Result<PlayerView>> Previous(Guid id, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.Previous());

	/// <summary>
	/// Brings the bot into the channel of a TeamSpeak user. While it plays, only someone in its channel may take it away, if
	/// only they may control it at all.
	/// </summary>
	public Task<Result<BotState>> Come(Guid id, ChatSender to, Requester by)
	{
		var free = by.Restriction == Refusal.NotInChannel && manager.Find(id)?.State.Player.State == PlayerState.Idle;
		return Find(id, free ? by with { Restriction = null } : by, RequesterRole.DJ).Then(bot => bot.Join(to.ClientId));
	}

	/// <summary>Sends the bot back to the channel of its settings.</summary>
	public Task<Result<BotState>> GoHome(Guid id, Requester by) =>
		Find(id, by, RequesterRole.DJ).Then(bot => bot.GoHome());

	/// <summary>
	/// Lets the bot write in chat, after what it is writing already. For answers to chat commands; nothing happens for a bot
	/// that does not exist.
	/// </summary>
	public void Answer(Guid id, ChatTarget target, ChatNotice notice) => manager.Find(id)?.Answer(target, notice);

	/// <summary>Who wrote a chat message to the bot, with what the chat roles of the bot allow the sender.</summary>
	public Result<Requester> ChatRequester(Guid id, ChatSender sender) =>
		manager.Find(id) is { } bot ? bot.Configuration.Roles.RequesterOf(sender) : Refusal.BotNotFound;

	/// <summary>Every chat message to any of the bots, with the ID of the bot. Raised on any thread.</summary>
	public event Action<Guid, ChatMessage>? ChatMessageReceived
	{
		add => manager.ChatMessageReceived += value;
		remove => manager.ChatMessageReceived -= value;
	}

	public Result<BotConfigurationView> Configuration(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Admin).Then<BotConfigurationView>(bot => bot.Configuration.View);

	/// <summary>
	/// Takes effect with the next connection, and whether the bot connects when the server starts with the next start.
	/// Another server address drops the passwords that are not given again.
	/// </summary>
	/// <param name="keepConnectOnStart">
	/// Whether <see cref="BotSettings.ConnectOnStart"/> stays as it is, for a requester that does not know it.
	/// </param>
	public Task<Result<BotConfigurationView>> Configure(Guid id, BotSettings settings, PasswordChanges passwords, Requester by,
		bool keepConnectOnStart = false) =>
		Find(id, by, RequesterRole.Admin).Then(bot =>
			Validate(settings, passwords).Then(valid =>
				bot.Configure(current => current.With(
					keepConnectOnStart ? valid with { ConnectOnStart = current.Settings.ConnectOnStart } : valid, passwords))));

	/// <summary>Who may control the bot in chat.</summary>
	public Result<ChatRoles> Roles(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Admin).Then<ChatRoles>(bot => bot.Configuration.Roles);

	/// <summary>Replaces who may control the bot in chat. Takes effect with the next chat message.</summary>
	public Task<Result<ChatRoles>> SetRoles(Guid id, ChatRoles roles, Requester by) =>
		Find(id, by, RequesterRole.Admin).Then(bot =>
			roles.Validated().Then(async valid =>
				(await bot.Configure(current => current with { Roles = valid })).Then<ChatRoles>(changed => changed.Roles)));

	/// <summary>The server groups of the voice server, to choose DJ groups from. Only known while the bot is connected.</summary>
	public Task<Result<IReadOnlyList<ServerGroup>>> ServerGroups(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Admin).Then(bot => bot.ServerGroups());

	/// <summary>The users on the voice server, to make DJs. Only known while the bot is connected.</summary>
	public Task<Result<IReadOnlyList<VoiceUser>>> OnlineUsers(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Admin).Then(bot => bot.OnlineUsers());

	/// <summary>Replaces the identity of the bot. Takes effect with the next connection.</summary>
	/// <param name="keyOffset">The key offset of identities that are kept without it.</param>
	public Task<Result<BotConfigurationView>> ImportIdentity(Guid id, Secret identity, ulong keyOffset, Requester by) =>
		Find(id, by, RequesterRole.Admin).Then(bot =>
			identities.Import(identity, keyOffset) is { } imported
				? bot.Configure(current => current with { Secrets = current.Secrets with { Identity = imported } })
				: Task.FromResult<Result<BotConfigurationView>>(Refusal.InvalidIdentity));

	/// <param name="control">
	/// Whether the requester wants more than to know what plays, which a <see cref="Requester.Restriction"/> forbids.
	/// </param>
	private Result<Bot> Find(Guid id, Requester by, RequesterRole minimum, bool control = true)
	{
		if (control && by.Restriction is { } restriction)
			return restriction;
		if (!by.IsAtLeast(minimum))
			return Refusal.Forbidden;
		return manager.Find(id) is { } bot ? bot : Refusal.BotNotFound;
	}

	/// <summary>A Listener may add to the queue only when the chat roles of the bot allow it.</summary>
	private Result<Bot> Enqueuing(Guid id, Requester by) =>
		Find(id, by, RequesterRole.Listener).Then<Bot>(bot =>
			by.IsAtLeast(RequesterRole.DJ) || bot.Configuration.Roles.ListenersMayPlay ? bot : Refusal.Forbidden);

	/// <summary>The item at a place in the queue as it is now, from 1 for the item that plays next.</summary>
	private static Result<QueueItem> At(Bot bot, int number) =>
		bot.State.Queue is var queue && number >= 1 && number <= queue.Count ? queue[number - 1] : Refusal.ItemNotFound;

	/// <summary>The requester whose items alone a Listener may skip or remove; <c>null</c> for anyone's.</summary>
	private static string? OwnItemsOnly(Requester by) => by.IsAtLeast(RequesterRole.DJ) ? null : by.Id;

	private static Result<BotSettings> Validate(BotSettings settings, PasswordChanges passwords) =>
		passwords.AreValid ? settings.Validated() : Refusal.InvalidPassword;
}

/// <param name="Items">In the order of the playlist; empty when nothing played.</param>
public sealed record SkippedItems(IReadOnlyList<QueueItem> Items);
