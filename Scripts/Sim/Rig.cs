using System;
using System.Text;

namespace Gdpyr.Sim;

/// <summary>What one slot of the chest rig holds (docs/LOADOUT_V2.md §4.3): two bits a slot on the wire.</summary>
public enum RigItem : byte
{
	Empty = 0,

	/// <summary>
	/// A spare for the primary, of the build's type (LR-D12): a magazine, a drum — which
	/// fills both slots of a chest pair — or a pump's shell carrier.
	/// </summary>
	Primary = 1,

	/// <summary>A loaded pistol magazine: twelve rounds (LR-D14).</summary>
	Pistol = 2,

	Grenade = 3,
}

/// <summary>Why <see cref="Rig.Fits"/> refuses a rig: the first rule it breaks.</summary>
public enum RigFault : byte
{
	None = 0,

	/// <summary>A primary spare in a kit with no primary.</summary>
	PrimaryWithoutPrimary,

	/// <summary>A drum anywhere but both slots of a chest pair (C1+C2 or C3+C4).</summary>
	DrumOutsideChestPair,

	/// <summary>More than <see cref="Rig.MaxGrenades"/> grenades.</summary>
	TooManyGrenades,
}

/// <summary>How many of each item a rig carries; a drum counts once.</summary>
public readonly struct RigCounts
{
	public readonly int Primary;
	public readonly int Pistol;
	public readonly int Grenades;

	public RigCounts(int primary, int pistol, int grenades)
	{
		Primary = primary;
		Pistol = pistol;
		Grenades = grenades;
	}
}

/// <summary>
/// The chest rig (docs/LOADOUT_V2.md §4.3, LR-D11): ten slots, C1–C4 on the chest between
/// the shoulder straps and W1–W6 across the cummerbund, three a side. Any slot takes any
/// one item; a drum takes a chest pair; at most four grenades.
///
/// Stored as two bits a slot (<see cref="Bits"/>), the v3 record's 20 bits (§10.1), so a
/// rig is a value: copied, compared and hashed as one integer.
/// </summary>
public struct Rig : IEquatable<Rig>
{
	public const int Slots = 10;
	public const int ChestSlots = 4;
	public const int CummerbundSlots = 6;
	public const int MaxGrenades = 4;
	public const int MaxDrums = ChestSlots / 2;

	public const int C1 = 0;
	public const int C2 = 1;
	public const int C3 = 2;
	public const int C4 = 3;
	public const int W1 = 4;
	public const int W2 = 5;
	public const int W3 = 6;
	public const int W4 = 7;
	public const int W5 = 8;
	public const int W6 = 9;

	/// <summary>The 20 bits a rig uses.</summary>
	public const uint Mask = (1u << (2 * Slots)) - 1u;

	private uint _bits;

	public Rig(uint bits) => _bits = bits & Mask;

	/// <summary>Slot <c>i</c>'s item in bits <c>2i</c> and <c>2i + 1</c>.</summary>
	public readonly uint Bits => _bits & Mask;

	public RigItem this[int slot]
	{
		readonly get => (uint)slot < Slots ? (RigItem)((_bits >> (2 * slot)) & 3u) : RigItem.Empty;
		set
		{
			if ((uint)slot >= Slots)
			{
				return;
			}

			int shift = 2 * slot;
			_bits = (_bits & ~(3u << shift) & Mask) | (((uint)value & 3u) << shift);
		}
	}

	public static Rig Empty => default;

	/// <summary>
	/// The default kit's rig (LR-D10): primary magazines in C1–C4 and W1, grenades in
	/// W2–W4, pistol magazines in W5–W6 — today's five magazines and three grenades, and the
	/// pistol's spares made items.
	/// </summary>
	public static Rig Default => Of(
		RigItem.Primary, RigItem.Primary, RigItem.Primary, RigItem.Primary,
		RigItem.Primary, RigItem.Grenade, RigItem.Grenade, RigItem.Grenade, RigItem.Pistol, RigItem.Pistol);

	/// <summary>A rig from its items in slot order, C1 first; slots not given are empty.</summary>
	public static Rig Of(params RigItem[] items)
	{
		var rig = Empty;
		for (int i = 0; i < Math.Min(items?.Length ?? 0, Slots); i++)
		{
			rig[i] = items[i];
		}

		return rig;
	}

	/// <summary>
	/// A rig holding <paramref name="primary"/> primary spares, <paramref name="grenades"/>
	/// grenades and <paramref name="pistol"/> pistol magazines, laid out as the default rig is:
	/// the spares from C1 in <see cref="ConsumptionOrder"/>, then the grenades, then the pistol
	/// magazines. A drum build's spares are drums, one to a chest pair, so at most two; the
	/// grenades are at most <see cref="MaxGrenades"/>; whatever does not fit the ten slots is
	/// left off. What a kit in the old form — so many magazines and grenades — is worn as
	/// (<see cref="Loadout.FromV1"/>).
	/// </summary>
	public static Rig Of(int primary, int grenades, int pistol, bool drums = false)
	{
		var rig = Empty;
		int slot = 0;
		if (drums)
		{
			for (int pair = 0; pair < Math.Min(Math.Max(primary, 0), MaxDrums); pair++)
			{
				rig[2 * pair] = RigItem.Primary;
				rig[(2 * pair) + 1] = RigItem.Primary;
				slot += 2;
			}
		}
		else
		{
			slot = Place(ref rig, slot, RigItem.Primary, primary);
		}

		slot = Place(ref rig, slot, RigItem.Grenade, Math.Min(grenades, MaxGrenades));
		Place(ref rig, slot, RigItem.Pistol, pistol);
		return rig;
	}

	private static int Place(ref Rig rig, int slot, RigItem item, int count)
	{
		for (int i = 0; i < count && slot < Slots; i++)
		{
			rig[slot++] = item;
		}

		return slot;
	}

	/// <summary>
	/// The order spares are used in (§4.3): chest left to right, then cummerbund left to
	/// right. Slot order, so the server and the owning client agree on which slot is spent
	/// without sending it; it changes only what the HUD shows spent (LR-D13).
	/// </summary>
	public static ReadOnlySpan<int> ConsumptionOrder => new[] { C1, C2, C3, C4, W1, W2, W3, W4, W5, W6 };

	public static bool IsChest(int slot) => slot is >= C1 and <= C4;

	/// <summary>The other slot of a chest pair (C1↔C2, C3↔C4), or -1 for a cummerbund slot.</summary>
	public static int PairOf(int slot) => IsChest(slot) ? slot ^ 1 : -1;

	/// <summary><c>C1</c>…<c>C4</c>, <c>W1</c>…<c>W6</c>.</summary>
	public static string SlotName(int slot) =>
		IsChest(slot) ? $"C{slot + 1}" : (uint)slot < Slots ? $"W{slot - ChestSlots + 1}" : "?";

	/// <summary>The slots holding <paramref name="item"/> (a drum is two).</summary>
	public readonly int Count(RigItem item)
	{
		int n = 0;
		for (int slot = 0; slot < Slots; slot++)
		{
			if (this[slot] == item)
			{
				n++;
			}
		}

		return n;
	}

	/// <summary>The first rule <paramref name="rig"/> breaks for <paramref name="build"/>, or <see cref="RigFault.None"/>.</summary>
	public static RigFault Check(in Rig rig, in PrimaryBuild build)
	{
		if (!build.HasPrimary && rig.Count(RigItem.Primary) > 0)
		{
			return RigFault.PrimaryWithoutPrimary;
		}

		if (build.HasDrum)
		{
			for (int slot = 0; slot < Slots; slot++)
			{
				if (rig[slot] == RigItem.Primary && (!IsChest(slot) || rig[PairOf(slot)] != RigItem.Primary))
				{
					return RigFault.DrumOutsideChestPair;
				}
			}
		}

		return rig.Count(RigItem.Grenade) > MaxGrenades ? RigFault.TooManyGrenades : RigFault.None;
	}

	/// <summary>Whether <paramref name="rig"/> can be worn with <paramref name="build"/> (LR-D11).</summary>
	public static bool Fits(in Rig rig, in PrimaryBuild build) => Check(rig, build) == RigFault.None;

	/// <summary>
	/// What a rig carries for <paramref name="build"/>: primary spares (a drum is one, and a
	/// drum out of its pair none), pistol magazines and grenades.
	/// </summary>
	public static RigCounts Counts(in Rig rig, in PrimaryBuild build)
	{
		int primary = 0;
		if (build.HasPrimary)
		{
			for (int slot = 0; slot < Slots; slot++)
			{
				if (rig[slot] != RigItem.Primary)
				{
					continue;
				}

				if (!build.HasDrum)
				{
					primary++;
				}
				else if (IsChest(slot) && (slot & 1) == 0 && rig[slot + 1] == RigItem.Primary)
				{
					primary++;
				}
			}
		}

		return new RigCounts(primary, rig.Count(RigItem.Pistol), rig.Count(RigItem.Grenade));
	}

	/// <summary>
	/// The rig after the build changes from <paramref name="from"/> to <paramref name="to"/>
	/// (LR-D12): primary spares are always the build's type, converted where they sit. To a
	/// drum, a chest pair with a spare becomes a drum — over its empty partner, or alone if
	/// the partner holds something else, in which case the spare is emptied — and every
	/// cummerbund spare is emptied. From a drum, each drum is two magazines or carriers. To
	/// no primary, every spare is emptied. <paramref name="emptied"/> is how many items were
	/// removed, a drum counting once, for the footer to say.
	/// </summary>
	public static Rig Convert(in Rig rig, in PrimaryBuild from, in PrimaryBuild to, out int emptied)
	{
		Rig result = rig;
		emptied = 0;
		if (!to.HasPrimary)
		{
			emptied = Counts(rig, from.HasPrimary ? from : PrimaryBuild.Default).Primary;
			for (int slot = 0; slot < Slots; slot++)
			{
				if (result[slot] == RigItem.Primary)
				{
					result[slot] = RigItem.Empty;
				}
			}

			return result;
		}

		if (!to.HasDrum)
		{
			return result;
		}

		for (int slot = C1; slot <= C4; slot += 2)
		{
			RigItem left = result[slot];
			RigItem right = result[slot + 1];
			bool hasSpare = left == RigItem.Primary || right == RigItem.Primary;
			if (!hasSpare)
			{
				continue;
			}

			if ((left == RigItem.Primary || left == RigItem.Empty) && (right == RigItem.Primary || right == RigItem.Empty))
			{
				result[slot] = RigItem.Primary;
				result[slot + 1] = RigItem.Primary;
				continue;
			}

			// The partner holds a pistol magazine or a grenade: the spare cannot become a drum.
			if (left == RigItem.Primary)
			{
				result[slot] = RigItem.Empty;
				emptied++;
			}

			if (right == RigItem.Primary)
			{
				result[slot + 1] = RigItem.Empty;
				emptied++;
			}
		}

		for (int slot = W1; slot <= W6; slot++)
		{
			if (result[slot] == RigItem.Primary)
			{
				result[slot] = RigItem.Empty;
				emptied++;
			}
		}

		return result;
	}

	/// <summary>
	/// <paramref name="rig"/> trimmed to one that <see cref="Fits"/> <paramref name="build"/>:
	/// primary spares a build cannot use are emptied as <see cref="Convert"/> empties them,
	/// and grenades past the fourth, in consumption order, are emptied.
	/// </summary>
	public static Rig Sanitize(Rig rig, in PrimaryBuild build)
	{
		if (!build.HasPrimary || build.HasDrum)
		{
			// A drum's spares that are not in a pair are emptied rather than grown into one:
			// trimming never adds weight.
			for (int slot = 0; slot < Slots; slot++)
			{
				bool keep = build.HasDrum && IsChest(slot) && rig[PairOf(slot)] == RigItem.Primary;
				if (rig[slot] == RigItem.Primary && !keep)
				{
					rig[slot] = RigItem.Empty;
				}
			}
		}

		int grenades = 0;
		foreach (int slot in ConsumptionOrder)
		{
			if (rig[slot] == RigItem.Grenade && ++grenades > MaxGrenades)
			{
				rig[slot] = RigItem.Empty;
			}
		}

		return rig;
	}

	/// <summary>
	/// The slots whose item has been used, a bit per slot (C1 the lowest), when
	/// <paramref name="primaryLeft"/> primary spares, <paramref name="pistolLeft"/> pistol
	/// magazines and <paramref name="grenadesLeft"/> grenades are left: of each kind the
	/// first ones in <see cref="ConsumptionOrder"/> are spent. A drum is spent in both its
	/// slots. What the HUD's rig strip draws hollow (§7.6).
	/// </summary>
	public static ushort Spent(in Rig rig, in PrimaryBuild build, int primaryLeft, int pistolLeft, int grenadesLeft)
	{
		RigCounts counts = Counts(rig, build);
		int primarySpent = Math.Max(counts.Primary - Math.Max(primaryLeft, 0), 0);
		int pistolSpent = Math.Max(counts.Pistol - Math.Max(pistolLeft, 0), 0);
		int grenadesSpent = Math.Max(counts.Grenades - Math.Max(grenadesLeft, 0), 0);
		ushort spent = 0;
		foreach (int slot in ConsumptionOrder)
		{
			switch (rig[slot])
			{
				case RigItem.Primary when build.HasDrum:
					// The pair's first slot spends the drum; its second follows it.
					if ((slot & 1) == 0 && primarySpent > 0)
					{
						primarySpent--;
						spent |= (ushort)(3 << slot);
					}

					break;
				case RigItem.Primary when primarySpent > 0:
					primarySpent--;
					spent |= (ushort)(1 << slot);
					break;
				case RigItem.Pistol when pistolSpent > 0:
					pistolSpent--;
					spent |= (ushort)(1 << slot);
					break;
				case RigItem.Grenade when grenadesSpent > 0:
					grenadesSpent--;
					spent |= (ushort)(1 << slot);
					break;
			}
		}

		return spent;
	}

	/// <summary>One character a slot, C1 first: <c>▣</c> primary, <c>▪</c> pistol, <c>◆</c> grenade, <c>□</c> empty.</summary>
	public override readonly string ToString()
	{
		var text = new StringBuilder(Slots + 1);
		for (int slot = 0; slot < Slots; slot++)
		{
			if (slot == W1)
			{
				text.Append('|');
			}

			text.Append(this[slot] switch
			{
				RigItem.Primary => '▣',
				RigItem.Pistol => '▪',
				RigItem.Grenade => '◆',
				_ => '□',
			});
		}

		return text.ToString();
	}

	public readonly bool Equals(Rig other) => Bits == other.Bits;

	public override readonly bool Equals(object obj) => obj is Rig other && Equals(other);

	public override readonly int GetHashCode() => (int)Bits;

	public static bool operator ==(Rig a, Rig b) => a.Equals(b);

	public static bool operator !=(Rig a, Rig b) => !a.Equals(b);
}
