using System.Collections.Generic;
using UnityEngine;

// Builds a perfect maze (exactly one route between any two cells) out of box
// colliders, using a recursive-backtracker carve.
//
// Walls are parented to this object and built in LOCAL space, so the whole
// maze can be moved or turned as one and everything follows - the same
// approach Grid3D uses for its lines. Generate it from Window > Maze
// Generator, in edit mode or while playing.
//
// Safe to have in the scene during a replay: ScenePlayback only touches
// objects that appear in the recording it loaded, so a maze built afterwards
// is left alone. SceneRecorder is the one that needed teaching - see
// ShouldSkip there, which excludes these walls the same way it excludes
// Grid3D's lines.
public class MazeGenerator : MonoBehaviour
{
    [Tooltip("Maze size in cells.")]
    public int width = 10;
    public int height = 10;

    [Tooltip("Size of one cell. This is the corridor width, so it wants to be " +
             "walkable - a couple of metres, not Grid3D's 0.5 line spacing.")]
    public float cellSize = 2f;

    public float wallHeight = 2f;
    public float wallThickness = 0.15f;

    [Tooltip("Same seed always gives the same maze. Change it for a new layout.")]
    public int seed = 0;

    [Tooltip("Centre the maze on this object instead of growing out of one " +
             "corner. On, because a zeroed GPS track starts at the origin and " +
             "a centred maze is the one the recorded path actually runs through.")]
    public bool centerOnOrigin = true;

    [Tooltip("Open the outer wall at the bottom-left and top-right cells.")]
    public bool openEntranceAndExit = true;

    [Tooltip("Build on Start as well. Off by default - a maze generated in the " +
             "editor is saved with the scene, and would otherwise be rebuilt " +
             "over the top of itself on entering Play mode.")]
    public bool generateOnStart = false;

    [Tooltip("Left empty, walls keep the default cube material.")]
    public Material wallMaterial;

    private const string WallName = "MazeWall";

    public int WallCount { get; private set; }

    private void Start()
    {
        if (generateOnStart)
            Generate();
    }

    public void Generate()
    {
        Clear();

        if (width < 1 || height < 1)
        {
            Debug.LogWarning($"{name}: maze needs to be at least 1x1 cells.", this);
            return;
        }

        // hWall[x, y] is the wall running along X on the south edge of cell
        // (x, y), so y goes one past the top row. vWall[x, y] is the wall
        // running along Z on the west edge, so x goes one past the last column.
        var hWall = new bool[width, height + 1];
        var vWall = new bool[width + 1, height];
        Fill(hWall, true);
        Fill(vWall, true);

        Carve(hWall, vWall);

        if (openEntranceAndExit)
        {
            hWall[0, 0] = false;
            hWall[width - 1, height] = false;
        }

        BuildWalls(hWall, vWall);
    }

    // Iterative rather than recursive: a 60x60 maze is 3600 cells deep in the
    // worst case, which is enough to be unkind to the stack.
    private void Carve(bool[,] hWall, bool[,] vWall)
    {
        // System.Random, not UnityEngine.Random, so a seed here is reproducible
        // and doesn't disturb global random state the rest of the game uses.
        var rng = new System.Random(seed);
        var visited = new bool[width, height];
        var stack = new Stack<Vector2Int>();
        var candidates = new List<Vector2Int>(4);

        visited[0, 0] = true;
        stack.Push(new Vector2Int(0, 0));

        while (stack.Count > 0)
        {
            Vector2Int c = stack.Peek();

            candidates.Clear();
            if (c.y + 1 < height && !visited[c.x, c.y + 1]) candidates.Add(new Vector2Int(c.x, c.y + 1));
            if (c.y - 1 >= 0 && !visited[c.x, c.y - 1]) candidates.Add(new Vector2Int(c.x, c.y - 1));
            if (c.x + 1 < width && !visited[c.x + 1, c.y]) candidates.Add(new Vector2Int(c.x + 1, c.y));
            if (c.x - 1 >= 0 && !visited[c.x - 1, c.y]) candidates.Add(new Vector2Int(c.x - 1, c.y));

            // Dead end - back up and look for somewhere else to branch from.
            if (candidates.Count == 0)
            {
                stack.Pop();
                continue;
            }

            Vector2Int n = candidates[rng.Next(candidates.Count)];

            // Knock out the one wall the two cells share.
            if (n.y > c.y) hWall[c.x, c.y + 1] = false;
            else if (n.y < c.y) hWall[c.x, c.y] = false;
            else if (n.x > c.x) vWall[c.x + 1, c.y] = false;
            else vWall[c.x, c.y] = false;

            visited[n.x, n.y] = true;
            stack.Push(n);
        }
    }

    // Consecutive walls in a line become ONE long box rather than one box per
    // cell edge. That matters here beyond tidiness: SceneRecorder writes a line
    // of JSON per transform per tick, so a 10x10 maze left unmerged would add
    // ~220 objects to every recorded frame instead of ~40.
    private void BuildWalls(bool[,] hWall, bool[,] vWall)
    {
        Vector3 origin = centerOnOrigin
            ? new Vector3(-width * cellSize * 0.5f, 0f, -height * cellSize * 0.5f)
            : Vector3.zero;

        for (int y = 0; y <= height; y++)
        {
            int runStart = -1;
            for (int x = 0; x <= width; x++)
            {
                bool solid = x < width && hWall[x, y];
                if (solid && runStart < 0)
                {
                    runStart = x;
                }
                else if (!solid && runStart >= 0)
                {
                    EmitRun(origin, runStart, x - 1, y, horizontal: true);
                    runStart = -1;
                }
            }
        }

        for (int x = 0; x <= width; x++)
        {
            int runStart = -1;
            for (int y = 0; y <= height; y++)
            {
                bool solid = y < height && vWall[x, y];
                if (solid && runStart < 0)
                {
                    runStart = y;
                }
                else if (!solid && runStart >= 0)
                {
                    EmitRun(origin, runStart, y - 1, x, horizontal: false);
                    runStart = -1;
                }
            }
        }
    }

    // from/to are inclusive cell indices along the run; lane is the index of
    // the line the run sits on.
    private void EmitRun(Vector3 origin, int from, int to, int lane, bool horizontal)
    {
        // Thickness added to the length so runs meeting at a corner overlap
        // into it rather than leaving a notch.
        float length = (to - from + 1) * cellSize + wallThickness;
        float center = (from + to + 1) * 0.5f * cellSize;
        float lanePos = lane * cellSize;

        Vector3 localPos = horizontal
            ? new Vector3(center, wallHeight * 0.5f, lanePos)
            : new Vector3(lanePos, wallHeight * 0.5f, center);

        Vector3 scale = horizontal
            ? new Vector3(length, wallHeight, wallThickness)
            : new Vector3(wallThickness, wallHeight, length);

        var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.name = WallName;
        wall.transform.SetParent(transform, false);
        wall.transform.localPosition = origin + localPos;
        wall.transform.localScale = scale;

        if (wallMaterial != null)
            wall.GetComponent<MeshRenderer>().sharedMaterial = wallMaterial;

        WallCount++;
    }

    public void Clear()
    {
        // Collected first: destroying while walking the child list reindexes it
        // underneath the loop and silently skips half the walls.
        var doomed = new List<GameObject>();
        for (int i = 0; i < transform.childCount; i++)
        {
            var child = transform.GetChild(i);
            if (child.name == WallName)
                doomed.Add(child.gameObject);
        }

        foreach (var wall in doomed)
        {
            if (Application.isPlaying) Destroy(wall);
            else DestroyImmediate(wall);
        }

        WallCount = 0;
    }

    private static void Fill(bool[,] array, bool value)
    {
        for (int x = 0; x < array.GetLength(0); x++)
            for (int y = 0; y < array.GetLength(1); y++)
                array[x, y] = value;
    }
}
