using System;
using System.Collections.Generic;
using Gdpyr.Core;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Godot;

namespace Gdpyr.Rts;

/// <summary>
/// Standing production (docs/SQUADS.md §4, SQ2): a barracks or a training structure queues a
/// given unit every so many seconds while the points last, without a click per unit. The
/// rules are the side's (<see cref="ProductionRules"/>, engine-free); this half reads the scene
/// for them and queues through <see cref="ApplyBuild"/> and <see cref="ApplyTrain"/>, as the
/// rule's setter and with the rule's tag, so that cost, ownership and refusal are a click's.
///
/// A rule acts as the strategist who last set it. When that peer is no longer a person or a
/// policy in a strategist seat, its rules pass to the other one, or are removed when there is
/// none (SQ-D4). A new round clears them, as it clears micro-autonomy's choices.
///
/// The rules go to strategist peers only, as <c>ServerProductionState</c>, whole, at most at
/// the barracks report's 5 Hz and only when they changed, and whole to a peer that takes the
/// chair. They are orders, and orders are not on the wire to the ground force (docs/NETCODE.md
/// §6.3).
/// </summary>
public partial class UnitManager
{
	/// <summary>Bytes counted for a set-production request, for the bandwidth HUD (docs/SQUADS.md §8).</summary>
	private const int SetProductionBytes = 8;

	private const int ProductionPausedBytes = 3;

	private const int ProductionReserveBytes = 6;

	/// <summary>The side's rules. Authority only: a client reads <see cref="TryProductionRule"/>.</summary>
	public ProductionRules Production { get; } = new();

	private ProductionSites _productionSites;

	/// <summary>The version each strategist peer was last sent. A peer that leaves the chair is forgotten.</summary>
	private readonly Dictionary<int, uint> _productionSent = new();

	private byte[] _productionPayload;
	private uint _productionPayloadVersion;
	private bool _productionPayloadValid;

	// What the last ServerProductionState said, on a client.
	private readonly ProductionRuleView[] _productionViews = new ProductionRuleView[ProductionStateCodec.MaxRules];
	private int _productionViewCount;
	private bool _productionViewPaused;
	private int _productionViewReserve;

	private static bool IsAuthority => NetworkManager.Instance is not { IsClient: true };

	/// <summary>Whether the side's rules are paused, as the authority has it or as it last said.</summary>
	public bool ProductionPaused => IsAuthority ? Production.Paused : _productionViewPaused;

	/// <summary>The balance below which rules may not spend (SQ-D2).</summary>
	public int ProductionReserve => IsAuthority ? Production.Reserve : _productionViewReserve;

	/// <summary>Rules the side has.</summary>
	public int ProductionRuleCount => IsAuthority ? Production.Count : _productionViewCount;

	/// <summary>The rule for <paramref name="kind"/> at <paramref name="site"/>, as the card draws it.</summary>
	public bool TryProductionRule(ProductionSite site, byte kind, out ProductionRuleView view)
	{
		if (IsAuthority)
		{
			int r = Production.Find(site, kind);
			view = r < 0 ? default : ViewOf(r, Production.At(r));
			return r >= 0;
		}

		for (int i = 0; i < _productionViewCount; i++)
		{
			if (_productionViews[i].Site == site && _productionViews[i].Kind == kind)
			{
				view = _productionViews[i];
				return true;
			}
		}

		view = default;
		return false;
	}

	private static ProductionRuleView ViewOf(int index, in ProductionRule rule) => new()
	{
		Index = (byte)index,
		Site = rule.Site,
		Kind = rule.Kind,
		IntervalSeconds = rule.IntervalSeconds,
		Squad = rule.Squad,
		Status = rule.Status,
		NextTick = rule.NextTick,
		Setter = rule.Setter,
	};

	// ---- requests -----------------------------------------------------------

	/// <summary>
	/// Sets the rule for <paramref name="kind"/> at <paramref name="site"/>: one every
	/// <paramref name="seconds"/>, to squad <paramref name="squad"/> (0 for none). Seconds 0
	/// removes it. Applied at once on the authority; a client asks.
	/// </summary>
	public void RequestProduction(ProductionSite site, byte kind, int seconds, byte squad)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			RpcId(1, MethodName.ClientSetProduction, (byte)site.Kind, site.Index, kind, seconds, squad);
			net.Stats.RecordSent(SetProductionBytes);
			return;
		}

		ApplyProduction(net?.LocalPeerId ?? 1, (byte)site.Kind, site.Index, kind, seconds, squad);
	}

	/// <summary>Stops every rule, keeping their settings, or starts them again.</summary>
	public void RequestProductionPaused(bool paused)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			RpcId(1, MethodName.ClientProductionPaused, paused);
			net.Stats.RecordSent(ProductionPausedBytes);
			return;
		}

		ApplyProductionPaused(net?.LocalPeerId ?? 1, paused);
	}

	/// <summary>Sets the balance below which rules may not spend.</summary>
	public void RequestProductionReserve(int points)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			RpcId(1, MethodName.ClientProductionReserve, points);
			net.Stats.RecordSent(ProductionReserveBytes);
			return;
		}

		ApplyProductionReserve(net?.LocalPeerId ?? 1, points);
	}

	/// <summary>An agent seat's <c>production</c> command (docs/SQUADS.md §9): the checks a person's request gets.</summary>
	public void ServerSetProduction(int senderPeerId, ProductionSite site, byte kind, int seconds, byte squad)
	{
		if (IsAuthority)
		{
			ApplyProduction(senderPeerId, (byte)site.Kind, site.Index, kind, seconds, squad);
		}
	}

	/// <summary>An agent seat's <c>production_paused</c> command.</summary>
	public void ServerProductionPaused(int senderPeerId, bool paused)
	{
		if (IsAuthority)
		{
			ApplyProductionPaused(senderPeerId, paused);
		}
	}

	/// <summary>An agent seat's <c>production_reserve</c> command.</summary>
	public void ServerProductionReserve(int senderPeerId, int points)
	{
		if (IsAuthority)
		{
			ApplyProductionReserve(senderPeerId, points);
		}
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientSetProduction(byte siteKind, byte siteIndex, byte kind, int seconds, byte squad)
	{
		if (NetworkManager.Instance is not { IsServer: true })
		{
			return;
		}

		NetworkManager.Instance.Stats.RecordReceived(SetProductionBytes);
		ApplyProduction(Multiplayer.GetRemoteSenderId(), siteKind, siteIndex, kind, seconds, squad);
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientProductionPaused(bool paused)
	{
		if (NetworkManager.Instance is not { IsServer: true })
		{
			return;
		}

		NetworkManager.Instance.Stats.RecordReceived(ProductionPausedBytes);
		ApplyProductionPaused(Multiplayer.GetRemoteSenderId(), paused);
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientProductionReserve(int points)
	{
		if (NetworkManager.Instance is not { IsServer: true })
		{
			return;
		}

		NetworkManager.Instance.Stats.RecordReceived(ProductionReserveBytes);
		ApplyProductionReserve(Multiplayer.GetRemoteSenderId(), points);
	}

	/// <summary>
	/// Validates and applies a rule request (docs/SQUADS.md §8), by <see cref="ProductionRequest.Check"/>:
	/// the sender is a strategist, the site exists and is theirs and trains, the squad exists,
	/// and the site makes the kind. Those count in <see cref="RejectedOrders"/>. A 33rd rule and
	/// a removal of a rule that is gone are a lagging card, and are skipped without counting.
	/// </summary>
	private void ApplyProduction(int senderPeerId, byte siteKind, byte siteIndex, byte kind, int seconds, byte squad)
	{
		if (seconds < 0 || seconds > ushort.MaxValue)
		{
			RejectedOrders++;
			return;
		}

		bool strategist = (CombatManager.Instance?.TeamOf(senderPeerId) ?? Team.GroundForce) == Team.Strategist;
		var site = new ProductionSite((ProductionSiteKind)Math.Min(siteKind, (byte)1), siteIndex);
		bool siteValid = ProductionRequest.IsSiteKind(siteKind) && ValidateProductionSite(senderPeerId, site);
		bool makes = siteValid && SiteMakes(site, kind, out _);
		int existing = Production.Find(site, kind);
		ProductionVerdict verdict = ProductionRequest.Check(strategist, siteValid, makes, squad, seconds,
			existing >= 0, Production.IsFull);

		switch (verdict)
		{
			case ProductionVerdict.Set:
				UnitDefinition definition = UnitCatalog.Definition(kind);
				uint tick = NetworkManager.Instance?.Tick ?? 0;
				int set = Production.Set(site, kind, seconds, squad, definition?.Cost ?? 0, definition?.BuildTicks ?? 0,
					senderPeerId, tick);
				EmitProductionRule(set,
					existing >= 0 ? AgentEventSchema.ProductionRuleChanged : AgentEventSchema.ProductionRuleSet);
				break;
			case ProductionVerdict.Removed:
				EmitProductionRule(existing, AgentEventSchema.ProductionRuleRemoved, senderPeerId);
				Production.Remove(existing, ProductionSitesOf());
				break;
			default:
				if (ProductionRequest.Counts(verdict))
				{
					RejectedOrders++;
				}

				break;
		}
	}

	private void ApplyProductionPaused(int senderPeerId, bool paused)
	{
		if ((CombatManager.Instance?.TeamOf(senderPeerId) ?? Team.GroundForce) != Team.Strategist)
		{
			RejectedOrders++;
			return;
		}

		Production.SetPaused(paused);
	}

	private void ApplyProductionReserve(int senderPeerId, int points)
	{
		if (points < 0 || (CombatManager.Instance?.TeamOf(senderPeerId) ?? Team.GroundForce) != Team.Strategist)
		{
			RejectedOrders++;
			return;
		}

		Production.SetReserve(points);
	}

	/// <summary>
	/// Whether <paramref name="site"/> is one <paramref name="senderPeerId"/> may queue at: a
	/// barracks by <see cref="ValidateBarracks"/>'s rule, a structure by <see cref="ValidateTrainer"/>'s.
	/// </summary>
	private bool ValidateProductionSite(int senderPeerId, ProductionSite site) =>
		site.Kind == ProductionSiteKind.Barracks
			? ValidateBarracks(senderPeerId, site.Index) != null
			: ValidateTrainer(senderPeerId, site.Index) != null;

	/// <summary>
	/// Whether the site makes <paramref name="kind"/>: a barracks what <see cref="ApplyBuild"/>
	/// takes, a structure exactly one of the kinds it trains (<see cref="ProductionRequest.StructureMakes"/>).
	/// </summary>
	private bool SiteMakes(ProductionSite site, byte kind, out UnitDefinition definition)
	{
		definition = UnitCatalog.TrySanitize(kind, out byte id) && id == kind ? UnitCatalog.Definition(id) : null;
		if (definition == null)
		{
			return false;
		}

		if (site.Kind == ProductionSiteKind.Barracks)
		{
			return definition.TrainedInBarracks;
		}

		Structure structure = StructureAt(site.Index);
		return structure != null && ProductionRequest.StructureMakes(structure.TrainsUnit,
			structure.TrainedKinds > 1 ? structure.TrainedUnit(1) : structure.TrainsUnit, structure.TrainedKinds, kind);
	}

	// ---- server: the tick ---------------------------------------------------

	/// <summary>
	/// First in the tick, before <see cref="ServerBuild"/>: rules at a site that is gone go
	/// with it, rules whose setter has left the chair pass on, and every due rule queues or
	/// says what it waits for.
	/// </summary>
	private void ServerProduction(uint tick)
	{
		if (Production.Count == 0)
		{
			return;
		}

		ProductionSites sites = ProductionSitesOf();
		DropLostProductionSites();
		HandOverProduction(sites);
		Production.Tick(tick, sites);
	}

	private ProductionSites ProductionSitesOf() => _productionSites ??= new ProductionSites(this);

	/// <summary>
	/// Removes the rules at a structure that is down, unfinished or another side's, and at a
	/// barracks that is not there. A structure's own fall removes them at once
	/// (<see cref="OnProductionSiteLost"/>); this is the net under it.
	/// </summary>
	private void DropLostProductionSites()
	{
		for (int r = 0; r < ProductionRules.Capacity; r++)
		{
			ProductionRule rule = Production.At(r);
			if (!rule.Active)
			{
				continue;
			}

			bool there = rule.Site.Kind == ProductionSiteKind.Barracks
				? BarracksAt(rule.Site.Index) is { Team: Team.Strategist }
				: StructureAt(rule.Site.Index) is { IsDestroyed: false, IsBuilt: true, Trains: true, Team: Team.Strategist };
			if (!there)
			{
				RemoveProductionSite(rule.Site);
			}
		}
	}

	/// <summary>A structure's queue went with it: so do its rules, before its slot is used again.</summary>
	private void OnProductionSiteLost(int structureSlot) =>
		RemoveProductionSite(ProductionSite.Structure(structureSlot));

	/// <summary>Removes every rule at a site that is gone, each with its <c>production_rule</c> record.</summary>
	private void RemoveProductionSite(ProductionSite site)
	{
		for (int r = 0; r < ProductionRules.Capacity; r++)
		{
			ProductionRule rule = Production.At(r);
			if (rule.Active && rule.Site == site)
			{
				EmitProductionRule(r, AgentEventSchema.ProductionRuleRemoved);
			}
		}

		Production.RemoveSite(site);
	}

	/// <summary>
	/// SQ-D4: every rule acts as a person or a policy in a strategist seat. A setter who is no
	/// longer one hands its rules to the other, or, with nobody there, they are removed.
	/// </summary>
	private void HandOverProduction(ProductionSites sites)
	{
		if (CombatManager.Instance is not { } combat)
		{
			return;
		}

		for (int r = 0; r < ProductionRules.Capacity; r++)
		{
			ProductionRule rule = Production.At(r);
			if (rule.Active && !IsCommandingPeer(combat, rule.Setter))
			{
				int to = CommandingPeerOtherThan(combat, rule.Setter);
				if (to == 0)
				{
					// Removed, with nobody to act as: a record for each before they go.
					for (int other = r; other < ProductionRules.Capacity; other++)
					{
						ProductionRule removed = Production.At(other);
						if (removed.Active && removed.Setter == rule.Setter)
						{
							EmitProductionRule(other, AgentEventSchema.ProductionRuleRemoved);
						}
					}
				}

				Production.HandOver(rule.Setter, to, sites);
				GD.Print($"[rts] production rules of peer {rule.Setter} "
					+ (to != 0 ? $"pass to peer {to}" : "are removed: no strategist left to act as")
					+ " (docs/SQUADS.md §4.3)");
			}
		}
	}

	/// <summary>A person or a policy in a strategist seat: whom a rule or a squad may act as (§4.3, §5.1).</summary>
	private static bool IsCommandingPeer(CombatManager combat, int peerId) =>
		peerId != 0 && combat.TeamOf(peerId) == Team.Strategist && !IsBotOrder(peerId);

	/// <summary>The other person or policy in a strategist seat, or 0.</summary>
	private static int CommandingPeerOtherThan(CombatManager combat, int peerId)
	{
		for (int i = 0; i < combat.PlayerCount; i++)
		{
			int other = combat.PlayerAt(i)?.PeerId ?? 0;
			if (other != peerId && IsCommandingPeer(combat, other))
			{
				return other;
			}
		}

		return 0;
	}

	/// <summary>
	/// A <c>production_rule</c> record (docs/SQUADS.md §9) for rule <paramref name="r"/>, as the
	/// table has it: the peer it acts as (<paramref name="peer"/> when given, else its setter),
	/// the site — a barracks' index, a structure's -(slot + 1), as <c>unit_built</c> names one —
	/// the unit, the interval, the squad and <paramref name="act"/>. Nothing for a rule not there.
	/// </summary>
	private void EmitProductionRule(int r, int act, int peer = 0)
	{
		if (AgentEventBus.Active == null || r < 0)
		{
			return;
		}

		ProductionRule rule = Production.At(r);
		if (!rule.Active)
		{
			return;
		}

		int site = rule.Site.Kind == ProductionSiteKind.Barracks ? rule.Site.Index : -(rule.Site.Index + 1);
		AgentEventBus.Emit(AgentEventKind.ProductionRule, NetworkManager.Instance?.Tick ?? 0,
			peer != 0 ? peer : rule.Setter, site, rule.Kind, rule.IntervalSeconds, rule.Squad, act);
	}

	/// <summary>A new round: no rules, and every strategist told so.</summary>
	private void ResetProduction()
	{
		Production.Clear();
		_productionViewCount = 0;
		_productionViewPaused = false;
		_productionViewReserve = 0;
	}

	/// <summary>The debug HUD's <c>production</c> row: rules on, rules waiting, and units queued by rules this round.</summary>
	public string DescribeProduction() =>
		$"{Production.Count} rules{(Production.Paused ? " paused" : string.Empty)}"
		+ $"  {Production.WaitingCount} waiting  {Production.QueuedCount} queued this round"
		+ (Production.Reserve > 0 ? $"  reserve {Production.Reserve}" : string.Empty)
		+ (Production.Refusals > 0 ? $"  {Production.Refusals} refused" : string.Empty);

	// ---- server: state ------------------------------------------------------

	/// <summary>
	/// The rules to every strategist peer that has not been sent this version, whole; at the
	/// barracks report's rate, so a burst of changes is one message. Encoded once a version.
	/// A ground peer is forgotten, so that taking the chair later sends it everything.
	/// </summary>
	private void SendProductionState()
	{
		if (!Multiplayer.HasMultiplayerPeer() || CombatManager.Instance is not { } combat)
		{
			return;
		}

		int[] peers = Multiplayer.GetPeers();
		for (int i = 0; i < peers.Length; i++)
		{
			int peerId = peers[i];
			if (combat.TeamOf(peerId) != Team.Strategist)
			{
				_productionSent.Remove(peerId);
				continue;
			}

			uint version = Production.Version;
			if (_productionSent.TryGetValue(peerId, out uint sent) && sent == version)
			{
				continue;
			}

			byte[] payload = ProductionPayload();
			RpcId(peerId, MethodName.ServerProductionState, payload);
			NetworkManager.Instance?.Stats.RecordSent(payload.Length);
			_productionSent[peerId] = version;
		}
	}

	private byte[] ProductionPayload()
	{
		if (!_productionPayloadValid || _productionPayloadVersion != Production.Version)
		{
			_productionPayload = ProductionStateCodec.Encode(Production);
			_productionPayloadVersion = Production.Version;
			_productionPayloadValid = true;
		}

		return _productionPayload;
	}

	// ---- client -------------------------------------------------------------

	/// <summary>Server → strategist clients: the side's rules, whole.</summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerProductionState(byte[] payload)
	{
		NetworkManager.Instance?.Stats.RecordReceived(payload?.Length ?? 0);
		if (ProductionStateCodec.TryDecode(payload, _productionViews, out bool paused, out int reserve, out int count))
		{
			_productionViewPaused = paused;
			_productionViewReserve = reserve;
			_productionViewCount = count;
		}
	}

	// ---- the side, as the rules see it --------------------------------------

	/// <summary>
	/// The scene behind <see cref="IProductionSites"/>: the side's ledger, its queues and the
	/// field. A rule queues through the click's own <see cref="ApplyBuild"/> or
	/// <see cref="ApplyTrain"/>, as its setter, with its tag. Allocates nothing.
	/// </summary>
	private sealed class ProductionSites : IProductionSites
	{
		private readonly UnitManager _units;

		public ProductionSites(UnitManager units) => _units = units;

		public int Balance => CombatManager.Instance?.Match.Strategist.Balance ?? 0;

		/// <summary>The field as <see cref="SpawnUnit"/> counts it: a unit made into a full field is refunded.</summary>
		public bool FieldFull => _units._ordered.Count >= SimConfig.MaxUnits;

		public bool QueueFull(ProductionSite site) => QueueOf(site)?.IsFull ?? true;

		public int CountOfTag(ProductionSite site, byte tag) => QueueOf(site)?.CountOfTag(tag) ?? 0;

		/// <summary>The click's own request, as the rule's setter with its tag; a unit queued is a <c>production_rule</c> record.</summary>
		public bool TryQueue(ProductionSite site, byte kind, int setter, byte tag)
		{
			bool queued = site.Kind == ProductionSiteKind.Barracks
				? _units.ApplyBuild(setter, site.Index, kind, tag)
				: _units.ApplyTrain(setter, site.Index, kind, tag);
			if (queued)
			{
				_units.EmitProductionRule(ProductionRules.RuleOf(tag), AgentEventSchema.ProductionRuleQueued);
			}

			return queued;
		}

		public void Retag(ProductionSite site, byte from, byte to) => QueueOf(site)?.Retag(from, to);

		private BuildQueue QueueOf(ProductionSite site) => site.Kind == ProductionSiteKind.Barracks
			? _units.BarracksAt(site.Index)?.Queue
			: _units.StructureAt(site.Index)?.Queue;
	}
}
