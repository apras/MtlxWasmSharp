using Xunit;

// The runtime is a process-wide singleton and every library call is
// serialized through one gate; the discovery scenarios additionally
// spawn child processes with arranged environments. Run the whole
// suite serially, like the console runner it replaces did.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
