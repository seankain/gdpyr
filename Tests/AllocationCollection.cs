using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Test classes whose 0 B checks need the process to themselves. They run after the parallel
/// tests, one at a time. While other tests allocate enough to drive background (gen 2)
/// collections, <see cref="System.GC.GetAllocatedBytesForCurrentThread"/> on a thread that
/// allocates nothing can still read one allocation quantum (about 8 KB) more than before, in
/// about 2 % of measurements: a 0 B check that ran beside them failed now and then without
/// anything being allocated.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AllocationCollection
{
	public const string Name = "allocation";
}
