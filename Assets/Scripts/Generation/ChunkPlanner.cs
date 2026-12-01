using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;

/// <summary>
/// Pre-calcula em paralelo (Parallel.ForEach) quais obstaculos de cada chunk
/// estao sobre o chao. Usa apenas dados puros (floats/structs) - nenhuma API da
/// Unity - entao e seguro rodar fora da thread principal.
/// O resultado e o mesmo que LevelGenerator.IsOnGround produziria na hora do spawn.
/// </summary>
public static class ChunkPlanner
{
    public static Dictionary<ChunkData, List<ChunkObstacle>> BuildValidObstacles(IList<ChunkData> chunks)
    {
        var result = new ConcurrentDictionary<ChunkData, List<ChunkObstacle>>();
        if (chunks == null) return new Dictionary<ChunkData, List<ChunkObstacle>>();

        // Copia para um array: evita ler a List da Unity enquanto outras threads rodam.
        var snapshot = new ChunkData[chunks.Count];
        chunks.CopyTo(snapshot, 0);

        Parallel.ForEach(snapshot, chunk =>
        {
            if (chunk == null) return;
            var valid = new List<ChunkObstacle>();
            if (chunk.obstacles != null)
            {
                foreach (var o in chunk.obstacles)
                    if (IsOnGround(chunk, o.localX)) valid.Add(o);
            }
            result[chunk] = valid;
        });

        return new Dictionary<ChunkData, List<ChunkObstacle>>(result);
    }

    public static bool IsOnGround(ChunkData chunk, float x)
    {
        if (chunk.ground == null) return false;
        foreach (var g in chunk.ground)
        {
            if (x >= g.startX && x <= g.startX + g.length) return true;
        }
        return false;
    }
}
