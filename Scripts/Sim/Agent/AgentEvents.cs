using System;

namespace Gdpyr.Sim.Agent;

/// <summary>What happened (docs/AGENT_API.md §8).</summary>
public enum AgentEventKind : byte
{
	RoundStart = 0,
	RoundEnd = 1,
	Kill = 2,
	Damage = 3,
	UnitBuilt = 4,
	UnitLost = 5,
	NodeCaptured = 6,
	SeatAttached = 7,
	SeatReleased = 8,
	StructurePlaced = 9,
	StructureBuilt = 10,
	StructureLost = 11,

	/// <summary>
	/// A computer strategist's commander squad took a new goal (docs/HTN_BOTS.md §5.3,
	/// H6). Only <c>--bot-ai htn</c> has squads; legacy never emits one.
	/// </summary>
	SquadTask = 12,

	/// <summary>
	/// The strategist side's fog picked up a ground-force player it did not have in
	/// sight at the refresh before (docs/NETCODE.md §6.2, H6). Either bot AI.
	/// </summary>
	ContactSpotted = 13,

	/// <summary>
	/// A resource node became contested — both sides inside its radius — or stopped
	/// being, with how long it was (docs/IMPLEMENTATION_PLAN.md §M5, H6).
	/// </summary>
	NodeContested = 14,

	/// <summary>A unit got into a vehicle (docs/VEHICLES.md §10).</summary>
	UnitEmbarked = 15,

	/// <summary>A unit got out of a vehicle: an unload, or thrown out alive from a wreck.</summary>
	UnitDisembarked = 16,

	/// <summary>A dropship touched down, with how many were aboard (V6).</summary>
	DropshipLanded = 17,

	/// <summary>
	/// A hand grenade left somebody's hand (docs/NETCODE.md §10.9): a player's or a
	/// unit's, and for a unit whether what it threw at was hidden from it
	/// (docs/TACTICS.md §5.4). Either bot AI.
	/// </summary>
	GrenadeThrown = 18,

	/// <summary>
	/// A unit started one of the tactics of docs/TACTICS.md §5 — taking cover from fire,
	/// firing back from it, a grenade at a hidden enemy, a marksman's hiding, peeking and
	/// relocating — by its <c>UnitGoal</c> number.
	/// Only a unit whose micro-autonomy is on, under <c>--bot-ai htn</c>.
	/// </summary>
	UnitTask = 19,

	/// <summary>
	/// A board squad's drill changed phase (docs/TACTICS.md §5.5): to ground, setting its
	/// base, bounding, grenades, the rush, and back to approaching or holding the point,
	/// by its <c>DrillPhase</c> number; 0 when the squad stops drilling. Only a squad with
	/// two units or more whose micro-autonomy is on, under <c>--bot-ai htn</c>.
	/// </summary>
	SquadDrill = 20,

	/// <summary>
	/// A player took a kit at a weapon locker (docs/LOADOUT.md §5.3): a person's request,
	/// a bot's locker run or a policy's <c>loadout</c> op, through the one validator.
	/// </summary>
	Kit = 21,

	/// <summary>
	/// A weapon locker's resupply gave a player something on this tick (docs/LOADOUT.md
	/// L-D7, §5.4): a pouch's rounds, a grenade, armour points, or several at once.
	/// </summary>
	Resupply = 22,

	/// <summary>
	/// A crew vehicle was asked for at the vehicle kiosk, and the answer
	/// (docs/GROUND_VEHICLES.md §11): every request, a person's panel or console and an agent's alike.
	/// </summary>
	VehicleRequested = 23,

	/// <summary>A crew vehicle — the ground force's 4x4 or helicopter — was put on the field.</summary>
	VehicleSpawned = 24,

	/// <summary>A player got into a crew vehicle's seat.</summary>
	VehicleEntered = 25,

	/// <summary>
	/// A player left a crew vehicle's seat: got out, was thrown out of its wreck, or was
	/// put down where they sat — dead, leaving, or the vehicle taken away.
	/// </summary>
	VehicleExited = 26,

	/// <summary>
	/// A round or a blast did a crew vehicle damage, after its armour (GV-D9). Nothing for
	/// a hit the armour took all of.
	/// </summary>
	VehicleDamaged = 27,

	/// <summary>A crew vehicle was destroyed (GV-D12): its crew are thrown out on the same tick.</summary>
	VehicleDestroyed = 28,

	/// <summary>
	/// A crew vehicle ran one of the strategist's units on foot over (GV-D17). The unit's
	/// <c>damage</c>, <c>kill</c> and <c>unit_lost</c> name weapon 15, the ram.
	/// </summary>
	VehicleRammed = 29,

	/// <summary>
	/// A scout drone went off on the strategist's strike order (docs/OUTPOST.md §3.3): which,
	/// why it went off by <see cref="StrikeEnd"/>, 1 when the blast killed a player, and where.
	/// </summary>
	UnitStrike = 30,

	/// <summary>
	/// An operative moved on its quarry (docs/OUTPOST.md §4.2): the phase it went into by
	/// <see cref="OperativePhase"/>, and what it did — 0 went into the phase, 1 threw smoke, 2
	/// stabbed, 3 stabbed and killed.
	/// </summary>
	Operative = 31,

	/// <summary>
	/// A rifleman, tank or heavy gunner took up an operative's call for covering fire
	/// (docs/OUTPOST.md §4.5), and where it was firing.
	/// </summary>
	CoveringFire = 32,

	/// <summary>
	/// A ground player's life under the strategist's unit fire, so far (docs/ENGAGEMENT.md
	/// §5 E0): cumulative, sent when it changes at most every quarter second and once more
	/// when the life ends. A reader takes the last record of each (peer, life). Only under
	/// <c>--bot-ai htn</c>.
	/// </summary>
	FireTaken = 33,

	/// <summary>
	/// Two or more unit grenades came to rest within 6 m of one ground player within 2 s
	/// (docs/ENGAGEMENT.md §5 E0): sent for each grenade that makes one. <c>--bot-ai htn</c> only.
	/// </summary>
	GrenadeVolley = 34,

	/// <summary>
	/// How a board squad stood while it fought (docs/ENGAGEMENT.md §5 E0): on its first
	/// contact, and every second while a member is engaging. <c>--bot-ai htn</c> only.
	/// </summary>
	SquadSpacing = 35,

	/// <summary>
	/// What a unit has fired this life, for how long it had something to fire at, and how
	/// long it fought, crouched and in cover (docs/ENGAGEMENT.md §5 E0): cumulative, sent when
	/// it changes at most every second and once more when the unit dies, with whether it died
	/// dry. A reader takes the last record of each unit. <c>--bot-ai htn</c> only.
	/// </summary>
	UnitFire = 36,

	/// <summary>
	/// A unit set off for resupply on its rounds alone, its health still good
	/// (docs/ENGAGEMENT.md §5 E0, §4.4). <c>--bot-ai htn</c> only.
	/// </summary>
	AmmoTrip = 37,

	/// <summary>
	/// A unit's plan first felt a window of fire (docs/ENGAGEMENT.md §4.6): how long after
	/// the window's first round. Under <c>--unit-pacing on</c> a seeded delay, so units
	/// near-missed by one round start reacting on different ticks; off, 0. Once a window per
	/// unit. <c>--bot-ai htn</c> only.
	/// </summary>
	FireFelt = 38,

	/// <summary>
	/// A unit took a hit token on a player, gave one up, or hit them without one
	/// (docs/ENGAGEMENT.md §4.2): its rounds may hit a player while it holds a token on them; a
	/// unit without one aims on the miss ring, so the last should not happen. How many hold one
	/// on that player after it, so a claim can bound them. Under <c>--unit-pacing on</c>,
	/// <c>--bot-ai htn</c> only.
	/// </summary>
	HitToken = 39,

	/// <summary>
	/// A board squad's drill finished a stretch of one bound's covering fire — a bound, the
	/// grenades or the rush under one bound serial (docs/ENGAGEMENT.md §4.6): its holders, how
	/// many it told to cover, and how many fired a round while holding. Under
	/// <c>--unit-pacing on</c> half the holders rest each bound, so at most half of them,
	/// rounded up, fire. <c>--bot-ai htn</c> only.
	/// </summary>
	DrillCover = 40,

	/// <summary>
	/// How a unit kept the cover rhythm this life (docs/ENGAGEMENT.md §4.3): the seconds it
	/// fought from a spot behind a low wall under a task that keeps the rhythm, of those the
	/// seconds it was crouched, and how many times its plan left its task while it was down
	/// in a pause, the player it last fired at still alive (each its own field). Cumulative, sent with <see cref="UnitFire"/> once it has kept the rhythm.
	/// Under <c>--unit-pacing on</c>, <c>--bot-ai htn</c> only.
	/// </summary>
	CoverRhythm = 41,

	/// <summary>
	/// A unit has run dry this life (docs/ENGAGEMENT.md §4.4): no rounds left and none coming
	/// from a reload. The load it carries full and the rounds it had fired by then, so a unit
	/// never filled shows its load. Once a run dry; filled, it can run dry again.
	/// <c>--bot-ai htn</c> only.
	/// </summary>
	UnitDry = 42,

	/// <summary>
	/// The commander has sent a squad back to fill up (<c>squad_task</c> goal 7, refill;
	/// docs/ENGAGEMENT.md §4.4): its members on the field, how many of them are dry, and its
	/// strength as a share of its strength at formation. <c>--bot-ai htn</c> only.
	/// </summary>
	SquadRefill = 43,

	/// <summary>
	/// A ground bot's life under the units' fire (docs/ENGAGEMENT.md §5 E8): over the life so
	/// far, the seconds its plan held <c>GroundFact.Suppressed</c> and of those the seconds it
	/// was down behind its wall; the life, as <see cref="FireTaken"/>'s. Sent with that life's
	/// <see cref="FireTaken"/> once it has been suppressed. <c>--bot-ai htn</c> only.
	/// </summary>
	GroundSuppressed = 44,

	/// <summary>
	/// A person's or a policy's squad (docs/SQUADS.md §5, §9): a squad command was given to it,
	/// its Take or Assault changed phase, or an order from anybody but its owner reached one of
	/// its attached members. The command, the phase, where it points, the seconds since it was
	/// given, the squad's members and the foreign orders since the command. Either bot AI.
	/// </summary>
	SquadCommand = 45,

	/// <summary>
	/// A standing production rule (docs/SQUADS.md §4, §9) was set, changed or removed, or
	/// queued its unit: who it acts as, the site, the unit, the interval, the squad, and which
	/// of those happened. Either bot AI.
	/// </summary>
	ProductionRule = 46,
}

/// <summary>
/// One record on the event stream.
///
/// **No reward function lives in the game.** What a trainer values is the
/// trainer's business, and baking one in would be a gameplay claim disguised as
/// plumbing. What the game owes is the raw record, because otherwise every
/// trainer re-derives kills from position deltas and gets it slightly wrong.
///
/// Three integers and three floats rather than a class per kind: the stream is
/// written on the tick and read off a socket, and
/// <see cref="AgentEventSchema"/> names the slots per kind so the JSON stays
/// readable and the layout stays allocation-free.
/// </summary>
public struct AgentEvent
{
	public AgentEventKind Kind;
	public uint Tick;
	public int A;
	public int B;
	public int C;
	public float X;
	public float Y;

	/// <summary>
	/// The sixth slot, added for a damage record's <c>absorbed</c> (docs/LOADOUT.md
	/// §5.2) when the five were all spoken for. Unnamed, and so never written, for
	/// every kind that does not use it.
	/// </summary>
	public float Z;

	/// <summary>
	/// The seventh and eighth slots, added for a damage record's <c>region</c> and
	/// <c>penetration</c> (docs/LOADOUT_V2.md §5.1, #121) when the six were all spoken for.
	/// Written only for a kind whose schema names eight slots.
	/// </summary>
	public int D;

	/// <inheritdoc cref="D"/>
	public float W;

	/// <summary>
	/// The ninth slot, added for a <c>squad_command</c> record's <c>foreign</c> (docs/SQUADS.md
	/// §9) when the eight were all spoken for. Written only for a kind whose schema names nine.
	/// </summary>
	public int E;

	public static AgentEvent Make(AgentEventKind kind, uint tick, int a = 0, int b = 0, int c = 0,
		float x = 0f, float y = 0f, float z = 0f, int d = 0, float w = 0f, int e = 0) =>
		new() { Kind = kind, Tick = tick, A = a, B = b, C = c, X = x, Y = y, Z = z, D = d, W = w, E = e };
}

/// <summary>
/// What each slot of an <see cref="AgentEvent"/> means, per kind. Published with
/// the observation schema at <c>welcome</c>, so a client names fields rather than
/// indexing a tuple.
/// </summary>
public static class AgentEventSchema
{
	/// <summary>
	/// A kill's <c>rounds_fired</c> when the victim was a unit or a structure, which
	/// carries no primary for it to count.
	/// </summary>
	public const float NoRoundsFired = -1f;

	/// <summary>A <c>kit</c> record's <c>primary</c> for a kit with none.</summary>
	public const int NoPrimary = -1;

	/// <summary>
	/// A <c>damage</c> record's <c>region</c> for a victim with no regions — a unit, a structure
	/// (docs/LOADOUT_V2.md §5.1). A player's is its <c>HitRegion</c>: 0 head, 1 neck, 2 torso,
	/// 3 arms, 4 groin, 5 legs.
	/// </summary>
	public const int NoRegion = -1;

	/// <summary>Slots every kind names: <c>A</c>, <c>B</c>, <c>C</c>, <c>X</c>, <c>Y</c>, <c>Z</c>.</summary>
	public const int BaseSlots = 6;

	/// <summary>Slots a kind names with the two a <c>damage</c> record added, <c>D</c> and <c>W</c>.</summary>
	public const int WideSlots = 8;

	/// <summary>Slots a kind may name: the eight, and the ninth a <c>squad_command</c> record added, <c>E</c>.</summary>
	public const int MaxSlots = 9;

	/// <summary>A <c>production_rule</c> record's <c>act</c>: a rule was set where there was none.</summary>
	public const int ProductionRuleSet = 0;

	/// <summary>A <c>production_rule</c> record's <c>act</c>: a rule there was changed, its interval or its squad.</summary>
	public const int ProductionRuleChanged = 1;

	/// <summary>
	/// A <c>production_rule</c> record's <c>act</c>: a rule was removed — asked to, its site
	/// lost, or its setter gone with nobody to hand it to.
	/// </summary>
	public const int ProductionRuleRemoved = 2;

	/// <summary>A <c>production_rule</c> record's <c>act</c>: a rule put its unit on the queue.</summary>
	public const int ProductionRuleQueued = 3;

	private static readonly string[][] Names =
	{
		new[] { "seed", "ground_tickets", "strategist_points", "duration_minutes", "", "" },  // RoundStart
		new[] { "outcome", "ground_tickets", "units_lost", "duration_minutes", "units_built", "" }, // RoundEnd
		// rounds_fired: the rounds a player victim's large slot fired in the life that just
		// ended (docs/LOADOUT.md L0); NoRoundsFired for a unit or a structure.
		new[] { "attacker", "victim", "weapon", "distance", "rounds_fired", "" },              // Kill
		// amount: the health a player victim lost, what a reward reads; absorbed: what its
		// armour took on top of that (docs/LOADOUT.md §5.2), 0 with none and for a unit or a
		// structure, whose armour is a scale and not a vest. region: where on a player it
		// landed (HitRegion's number), NoRegion for anything else; penetration: the round's,
		// what the armour's share is kept by (docs/LOADOUT_V2.md §5.1, LR-D9).
		new[] { "attacker", "victim", "weapon", "amount", "remaining", "absorbed", "region", "penetration" }, // Damage
		// A unit a sniper tower or pillbox trained names it as barracks -(slot + 1)
		// (docs/NETCODE.md §10.8): negative is "not a barracks" to a reader that only knows those.
		new[] { "unit", "tier", "barracks", "x", "z", "" },                                    // UnitBuilt
		new[] { "unit", "tier", "killer", "x", "z", "" },                                      // UnitLost
		new[] { "node", "owner", "claimant", "x", "z", "" },                                   // NodeCaptured
		// No slot may be called "kind" or "tick": WriteEvent already writes those two
		// for every record, and a duplicate key is a JSON document a strict reader
		// throws on rather than one it merges.
		new[] { "seat", "policy", "step_mul", "", "", "" },                                    // SeatAttached
		new[] { "seat", "policy", "reason", "", "", "" },                                      // SeatReleased
		// A structure is named by its slot here and by OwnerId.ForStructure(slot) as
		// the attacker or victim of a kill or damage record (docs/NETCODE.md §10.5).
		new[] { "structure", "type", "builders", "x", "z", "" },                               // StructurePlaced
		new[] { "structure", "type", "", "x", "z", "" },                                       // StructureBuilt
		new[] { "structure", "type", "killer", "x", "z", "" },                                 // StructureLost
		// The strategist's peer id, the commander's squad slot, and the goal by its
		// CommandGoal number (0 when the squad disbands); x and z are where the goal's
		// order points.
		new[] { "strategist", "squad", "goal", "x", "z", "" },                                // SquadTask
		// The player spotted, the tier of the unit that saw it (-1 for a structure),
		// and 1 when nothing had seen it before this round.
		new[] { "peer", "observer", "first", "x", "z", "" },                                   // ContactSpotted
		// Who holds the node; 1 when the contest starts and 0 when it ends; and for an
		// end, the ticks it lasted. One that the round ends in the middle of has no end.
		new[] { "node", "owner", "contested", "ticks", "", "" },                              // NodeContested
		// The passenger, the vehicle it got into or out of, the passenger's tier, and
		// where it was: at the vehicle for a boarding, at the place it got out for the other.
		new[] { "unit", "vehicle", "tier", "x", "z", "" },                                     // UnitEmbarked
		new[] { "unit", "vehicle", "tier", "x", "z", "" },                                     // UnitDisembarked
		new[] { "unit", "aboard", "", "x", "z", "" },                                          // DropshipLanded
		// Who threw it as an owner id; its catalog id, -1 for a player; 1 when a unit threw
		// at something hidden from it, 0 when it could see it, -1 for a player, whose aim
		// is its own; and where the thrower stood.
		new[] { "thrower", "tier", "hidden", "x", "z", "" },                                   // GrenadeThrown
		// The unit, its catalog id, the goal by its UnitGoal number — 18 take cover from
		// fire, 19 return fire, 20 throw a grenade, 21 to hide, 22 pop out, 23 fire from a
		// peek, 24 duck, 25 relocate, 26 suppress a place, 27 fill its belt, and in its
		// squad's drill 28 to ground, 29 to a fire position, 30 bound, 31 hold and 32 rush —
		// and where it was when it started it.
		new[] { "unit", "tier", "goal", "x", "z", "" },                                        // UnitTask
		// The board squad's slot, the phase by its DrillPhase number — 1 approach, 2 hold the
		// point, 3 go to ground, 4 set the base, 5 bound, 6 grenades, 7 rush, 0 no drill —
		// how many of its units take part, and its threat point, else where its order goes.
		new[] { "squad", "phase", "elements", "x", "z", "" },                                  // SquadDrill
		// The player; the primary's catalog id, -1 for none; the vest's tier, 0 none to 3
		// heavy; and the pouches: magazines and grenades (docs/LOADOUT.md §5.3).
		new[] { "peer", "primary", "armour", "magazines", "grenades", "" },                    // Kit
		// The player; the primary rounds, grenades and armour points the locker gave on this
		// tick; the ticks since anything last hurt them, -1 for never this life — never under
		// 180, the lockout (docs/LOADOUT.md L-D7); and the pistol rounds (docs/LOADOUT_V2.md §5.3).
		new[] { "peer", "rounds", "grenades", "armour", "since_hurt", "pistol" },              // Resupply
		// Crew vehicles (docs/GROUND_VEHICLES.md §11). A vehicle is named by its slot, 0 to 3,
		// as the vehicle record names it; its type by CrewVehicleKind, 0 the 4x4 and 1 the
		// helicopter ("kind" is every record's own); a seat by its SeatRole, 0 the controls,
		// 1 the gun, 2 a passenger's.
		// The refusal is KioskRefusal's number, 0 for taken.
		new[] { "peer", "type", "refusal", "", "", "" },                                       // VehicleRequested
		// peer: who asked for it, 0 for nobody.
		new[] { "vehicle", "type", "peer", "x", "z", "" },                                     // VehicleSpawned
		new[] { "peer", "vehicle", "seat", "", "", "" },                                       // VehicleEntered
		// x and z: where they were put down.
		new[] { "peer", "vehicle", "seat", "x", "z", "" },                                     // VehicleExited
		// dealt: what the hull took after its armour; health: what it has left.
		new[] { "attacker", "vehicle", "weapon", "dealt", "health", "" },                      // VehicleDamaged
		new[] { "attacker", "vehicle", "weapon", "x", "z", "" },                               // VehicleDestroyed
		// killer: the peer credited, 0 for nobody; speed: the hull's into the unit [m/s].
		new[] { "vehicle", "unit", "killer", "speed", "x", "z" },                              // VehicleRammed
		// The drone; why it went off, by StrikeEnd — 1 arrived, 2 an enemy came near, 3 it
		// flew into something, 4 its time ran out; 1 when a player died of it; where.
		new[] { "unit", "end", "killed", "x", "z", "" },                                       // UnitStrike
		// The operative; the phase by OperativePhase — 1 bound, 2 hold, 3 smoke, 4 dash, 5
		// close; what it did — 0 went into the phase, 1 threw smoke, 2 stabbed, 3 stabbed and
		// killed; and where it was.
		new[] { "unit", "phase", "act", "x", "z", "" },                                        // Operative
		// The unit answering, its catalog id, and the point it is firing at.
		new[] { "unit", "tier", "", "x", "z", "" },                                            // CoveringFire
		// Engagement pacing (docs/ENGAGEMENT.md §5 E0). The player; over the life so far,
		// unit rounds that hit them, that went within 1.5 m of their axis (or whose blast
		// reached them) and did not, and the seconds from the first unit seeing them to the
		// first unit round fired at them and to the first hit, -1 for none yet; the most
		// units with them as their target on one tick; the unit rounds fired at them; and
		// the life, the tick it was first counted on.
		new[] { "peer", "hits", "near_misses", "seen_to_hit", "seen_to_round", "most_lines", "rounds_at", "life" }, // FireTaken
		// The player; how many unit grenades came to rest within 6 m of them in the 2 s up
		// to this one, this one included; where it lay.
		new[] { "peer", "grenades", "", "x", "z", "" },                                        // GrenadeVolley
		// The board squad's slot; its members on the field; the largest group of them
		// within 5 m of each other by single linkage; the mean distance from each engaging
		// member to its nearest squad-mate [m], -1 with none; how many are engaging; and 1
		// on its first contact.
		new[] { "squad", "members", "largest_group", "nearest", "engaged", "first" },          // SquadSpacing
		// The unit, its catalog id; over its life so far, the rounds it fired and the seconds
		// it had the trigger to pull — something to fire at, engaging, standing, rounds left,
		// as the trigger was before docs/ENGAGEMENT.md — so rounds over seconds is its rate of
		// fire; 1 when it is dry, no rounds and not reloading; and 1 on the record of its death.
		// The unit, its catalog id, rounds fired, seconds with the trigger to pull, seconds
		// engaging, of those crouched, how it ended (0 alive, 1 dead, 2 dead and dry), and of
		// the engaging seconds those in cover.
		new[] { "unit", "tier", "rounds_fired", "trigger_seconds", "engaged_seconds", "crouched_seconds", "end",
			"cover_seconds" },                                                                 // UnitFire
		// The unit, its catalog id, the rounds it had left, and where it was.
		new[] { "unit", "tier", "rounds", "x", "z", "" },                                      // AmmoTrip
		// The unit, its catalog id, the worst fire in the window when it felt it (1 a near
		// miss, 2 a hit), the seconds from the window's first round, and where it stood.
		new[] { "unit", "tier", "fire", "delay", "x", "z" },                                    // FireFelt
		// The unit, its catalog id, the player as a peer id, how many units hold a token on
		// that player now, its own included if it took one, how far it is from them (-1 for one
		// given up), the seconds it waited for a token it took (0 otherwise), and what it did:
		// 1 took a token, 0 gave one up, 2 hit the player with a bullet while it held no token
		// on them.
		new[] { "unit", "tier", "peer", "holders", "meters", "waited", "act", "" },             // HitToken
		// The board squad's slot, the bound's serial, the members that held in it, how many
		// of them fired a round while holding, how many of those beyond half the holders
		// rounded up (0 when at most half fired), and how many it told to cover.
		new[] { "squad", "serial", "holders", "fired", "over", "covering" },                     // DrillCover
		// The unit, its catalog id, and over its life so far how many times its plan left its
		// task while it was down in a pause, the seconds it fought keeping the rhythm, and of
		// those the seconds crouched.
		new[] { "unit", "tier", "left_down", "rhythm_seconds", "crouched_seconds", "" },         // CoverRhythm
		// The unit, its catalog id, the rounds it carries full, the rounds it had fired this
		// life when it ran dry, and where it was.
		new[] { "unit", "tier", "full", "rounds_fired", "x", "z" },                              // UnitDry
		// The strategist's peer id, the squad's slot, its members on the field, how many of
		// them are dry, and its strength over its strength at formation.
		new[] { "strategist", "squad", "members", "dry", "share", "" },                          // SquadRefill
		// The ground bot; over its life so far the seconds it was suppressed and of those the
		// seconds it was ducking; the life, the tick it was first counted on.
		new[] { "peer", "", "", "suppressed_seconds", "ducking_seconds", "life" },               // GroundSuppressed
		// docs/SQUADS.md §9. The peer whose command it is (the squad's owner); the squad, 1-8 as
		// on screen; the command by SquadCommandKind's number — 1 move, 2 attack, 3 patrol, 4
		// defend, 5 stop, 6 take, 7 assault; where it points: a Take's or an Assault's staging
		// point while it gathers, else its target; the seconds since the command was given; the
		// phase by RosterPhase's — 0 none (a plain order), 1 gathering, 2 striking, 3 holding,
		// 4 done; the squad's members; and the orders from anybody else to its attached members
		// since the command.
		new[] { "peer", "squad", "command", "x", "z", "seconds", "phase", "members", "foreign" }, // SquadCommand
		// docs/SQUADS.md §4, §9. The peer the rule acts as; the site, a barracks' index or a
		// structure's -(slot + 1), as unit_built's barracks; the unit by catalog id; the
		// interval [s]; the squad its units join, 1-8, 0 for none; and what happened — 0 set,
		// 1 changed, 2 removed, 3 queued its unit.
		new[] { "peer", "site", "tier", "interval", "squad", "act" },                           // ProductionRule
	};

	private static readonly string[] Kinds =
	{
		"round_start", "round_end", "kill", "damage", "unit_built", "unit_lost", "node_captured",
		"seat_attached", "seat_released", "structure_placed", "structure_built", "structure_lost",
		"squad_task", "contact_spotted", "node_contested", "unit_embarked", "unit_disembarked", "dropship_landed",
		"grenade_thrown", "unit_task", "squad_drill", "kit", "resupply",
		"vehicle_requested", "vehicle_spawned", "vehicle_entered", "vehicle_exited", "vehicle_damaged",
		"vehicle_destroyed", "vehicle_rammed", "unit_strike", "operative", "covering_fire",
		"fire_taken", "grenade_volley", "squad_spacing", "unit_fire", "ammo_trip", "fire_felt", "hit_token",
		"drill_cover", "cover_rhythm", "unit_dry", "squad_refill", "ground_suppressed", "squad_command",
		"production_rule",
	};

	/// <summary>The highest kind there is. Everything from 0 to this has a name and a slate of fields.</summary>
	public static AgentEventKind Last => (AgentEventKind)(Kinds.Length - 1);

	public static string NameOf(AgentEventKind kind) =>
		(byte)kind < Kinds.Length ? Kinds[(byte)kind] : "unknown";

	/// <summary>
	/// Names for <c>A</c>, <c>B</c>, <c>C</c>, <c>X</c>, <c>Y</c>, <c>Z</c>, for a kind that
	/// has them <c>D</c> and <c>W</c>, and for one that has it <c>E</c>. An empty name means the
	/// slot is unused.
	/// </summary>
	public static ReadOnlySpan<string> FieldsOf(AgentEventKind kind) =>
		(byte)kind < Names.Length ? Names[(byte)kind] : Array.Empty<string>();
}

/// <summary>
/// The event stream: a fixed ring the tick writes into and sessions read out of
/// by sequence number.
///
/// Fixed rather than grown because it is written from inside the simulation tick,
/// and a reader that has fallen far enough behind to lose records is told how many
/// it lost rather than being allowed to believe it saw everything.
/// </summary>
public sealed class AgentEventLog
{
	/// <summary>Records retained. ~8 seconds of a busy round.</summary>
	public const int Capacity = 1024;

	private readonly AgentEvent[] _ring = new AgentEvent[Capacity];

	/// <summary>Records ever written. A reader's cursor is one of these.</summary>
	public ulong Sequence { get; private set; }

	/// <summary>Records overwritten before anyone read them.</summary>
	public ulong Dropped { get; private set; }

	public void Emit(in AgentEvent record)
	{
		_ring[(int)(Sequence % Capacity)] = record;
		Sequence++;
	}

	/// <summary>
	/// Copies every record written since <paramref name="cursor"/>.
	///
	/// A cursor older than the ring is advanced to the oldest record still held and
	/// the gap is reported in <paramref name="lost"/>, because a trainer that
	/// silently misses a kill would train on a reward it never saw.
	/// </summary>
	public int Since(ulong cursor, Span<AgentEvent> into, out ulong next, out ulong lost)
	{
		lost = 0;
		ulong oldest = Sequence > Capacity ? Sequence - Capacity : 0;

		if (cursor < oldest)
		{
			lost = oldest - cursor;
			cursor = oldest;
		}

		int count = 0;
		while (cursor < Sequence && count < into.Length)
		{
			into[count++] = _ring[(int)(cursor % Capacity)];
			cursor++;
		}

		next = cursor;
		return count;
	}

	public void Clear()
	{
		Sequence = 0;
		Dropped = 0;
		Array.Clear(_ring);
	}
}

/// <summary>
/// Where the game posts events, without having to know whether anybody is
/// listening.
///
/// <see cref="Active"/> is null unless <c>--agent-api</c> was passed, so the call
/// sites scattered through <c>CombatManager</c>, <c>UnitManager</c> and
/// <c>EconomyService</c> cost a null check on a round nobody is watching. This
/// stream is also most of M8's per-round CSV, which is the ordering argument for
/// building it first (docs/AGENT_API.md §8).
/// </summary>
public static class AgentEventBus
{
	/// <summary>Set by the agent server while it is listening; null otherwise.</summary>
	public static AgentEventLog Active { get; set; }

	public static void Emit(AgentEventKind kind, uint tick, int a = 0, int b = 0, int c = 0,
		float x = 0f, float y = 0f, float z = 0f, int d = 0, float w = 0f, int e = 0) =>
		Active?.Emit(AgentEvent.Make(kind, tick, a, b, c, x, y, z, d, w, e));
}
