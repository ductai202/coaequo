// Each Docker-backed integration class owns its containers; avoid overloading
// the local engine or serializing unrelated production services.
[assembly: Xunit.v3.Parallelization(MaxThreads = 2)]
