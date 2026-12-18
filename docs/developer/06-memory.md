# Memory

The service holds only the work in hand. Reading the topic back goes one message at a time;
librdkafka keeps at most 4 MB fetched and 16 MB queued (`KafkaOptions.LimitBuffers`).
`IdleMemoryTrimmer` checks every 10 s; after at least 32 MB of work, once less than 8 MB came in the
last 10 s, it runs a compacting collection and `malloc_trim`.

Runtime settings are environment variables in `Server/Api/Dockerfile` (the CI image sets the same):

| Setting | Why |
| --- | --- |
| `DOTNET_gcServer=0` | Workstation GC: one heap instead of one per core |
| `DOTNET_GCConserveMemory=5` | Compacts sooner rather than growing the heap |
| `DOTNET_GCHeapHardLimit=0x10000000` | 256 MB safety net; 10,000 use cases take well below 100 MB |
| `DOTNET_TieredPGO=0` | No instrumented code for profile-guided optimization |
| `MALLOC_ARENA_MAX=2` | Two glibc arenas instead of eight per core |
