using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using V12.Core;

namespace V12.Voxel;

/// <summary>
/// Runs chunk meshing and sector merging on the thread pool.
///
/// The game thread owns every piece of ECS state: it snapshots the density grid
/// for a chunk, or the chunk mesh references for a sector, and ships an immutable
/// description to a worker. Workers only run pure geometry code, so no world
/// mutation ever happens off the game thread. Completed jobs are drained on the
/// next fixed update and installed there.
///
/// Concurrency is bounded twice: a semaphore caps how many workers run at once,
/// and a soft in-flight limit caps how many queued jobs can hold sample copies.
/// </summary>
internal sealed class VoxelAsyncMesher
{
    public enum JobKind
    {
        CreateChunk,
        RemeshChunk,
        Sector,
    }

    public readonly record struct Result(
        JobKind Kind,
        VoxelChunkKey Chunk,
        int ChunkVersion,
        bool Skirt,
        VoxelSectorKey Sector,
        VoxelMeshData Data,
        bool Ok);

    private readonly ConcurrentQueue<Result> _completed = new();
    private readonly SemaphoreSlim _chunkSlots;
    private readonly SemaphoreSlim _sectorSlots;
    private readonly int _maxChunkInFlight;
    private readonly int _maxSectorInFlight;

    private int _chunkInFlight;
    private int _sectorInFlight;

    public VoxelAsyncMesher(int workerCount)
    {
        int workers = Math.Clamp(workerCount, 1, 16);
        WorkerCount = workers;

        _chunkSlots = new SemaphoreSlim(workers, workers);
        _sectorSlots = new SemaphoreSlim(Math.Max(1, workers - 1), Math.Max(1, workers - 1));

        _maxChunkInFlight = Math.Max(2, workers * 3);
        _maxSectorInFlight = Math.Max(1, workers * 2);
    }

    public int WorkerCount { get; }

    public int ChunksInFlight => _chunkInFlight;
    public int SectorsInFlight => _sectorInFlight;

    public bool CanDispatchChunk => _chunkInFlight < _maxChunkInFlight;
    public bool CanDispatchSector => _sectorInFlight < _maxSectorInFlight;

    /// <summary>
    /// Queues one chunk mesh. The density grid is copied on the game thread
    /// first, because a brush may rewrite the cached grid while the worker runs.
    /// </summary>
    public bool TryBuildChunk(
        VoxelTerrain terrain,
        VoxelChunkKey key,
        int version,
        bool skirt,
        bool create)
    {
        ArgumentNullException.ThrowIfNull(terrain);

        if (_chunkInFlight >= _maxChunkInFlight || !_chunkSlots.Wait(0))
            return false;

        float[] samples = (float[])terrain.GetChunkSamples(key).Clone();
        _chunkInFlight++;

        try
        {
            _ = Task.Run(() =>
            {
                VoxelMeshData data = VoxelMeshData.Empty;
                bool ok = false;

                try
                {
                    // Pure geometry: reads the settings, the sample copy and the
                    // analytic base field. It never touches an override dictionary,
                    // the ECS or a chunk cache.
                    data = VoxelSurfaceNets.Build(terrain, key, samples, skirt);
                    ok = true;
                }
                catch (Exception exception)
                {
                    GameRoot.Log?.Error(
                        "[Voxel] Async chunk mesh failed for {Key}: {Message}",
                        key, exception.Message);
                }
                finally
                {
                    _chunkSlots.Release();
                }

                _completed.Enqueue(new Result(
                    create ? JobKind.CreateChunk : JobKind.RemeshChunk,
                    key, version, skirt, default, data, ok));
            });
        }
        catch (Exception exception)
        {
            _chunkInFlight--;
            _chunkSlots.Release();
            GameRoot.Log?.Error(
                "[Voxel] Could not queue a chunk mesh for {Key}: {Message}",
                key, exception.Message);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Queues one sector merge. The parts list is a fresh copy of immutable mesh
    /// array references, so the planet can reuse its scratch list immediately.
    /// </summary>
    public bool TryBuildSector(
        VoxelSectorKey sector,
        IReadOnlyList<(VoxelMeshData Data, Vector3 Offset)> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);

        if (_sectorInFlight >= _maxSectorInFlight || !_sectorSlots.Wait(0))
            return false;

        _sectorInFlight++;

        try
        {
            _ = Task.Run(() =>
            {
                VoxelMeshData data = VoxelMeshData.Empty;
                bool ok = false;

                try
                {
                    data = VoxelSectorBuilder.Build(parts);
                    ok = true;
                }
                catch (Exception exception)
                {
                    GameRoot.Log?.Error(
                        "[Voxel] Async sector merge failed for {Sector}: {Message}",
                        sector, exception.Message);
                }
                finally
                {
                    _sectorSlots.Release();
                }

                _completed.Enqueue(new Result(
                    JobKind.Sector, default, 0, false, sector, data, ok));
            });
        }
        catch (Exception exception)
        {
            _sectorInFlight--;
            _sectorSlots.Release();
            GameRoot.Log?.Error(
                "[Voxel] Could not queue a sector merge for {Sector}: {Message}",
                sector, exception.Message);
            return false;
        }

        return true;
    }

    /// <summary>Drains completed jobs on the game thread. Returns how many.</summary>
    public int Drain(List<Result> into)
    {
        ArgumentNullException.ThrowIfNull(into);

        int count = 0;
        while (_completed.TryDequeue(out Result result))
        {
            if (result.Kind == JobKind.Sector)
                _sectorInFlight = Math.Max(0, _sectorInFlight - 1);
            else
                _chunkInFlight = Math.Max(0, _chunkInFlight - 1);

            into.Add(result);
            count++;
        }

        return count;
    }
}
