using System.Collections.Generic;
using UnityEngine;

// Builds a perfect maze (exactly one route between any two cells) out of box
// colliders, using a recursive-backtracker carve. By default it's built
// around the character: they stand in the centre cell, the carve starts
// there, and the only way out is one gap at the furthest edge cell.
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

    [Tooltip("Who the maze is built around. Left empty, the GpsPositioner " +
             "object is used.")]
    public Transform character;

    [Tooltip("Build the maze around the character, with the character standing " +
             "in its centre cell and the carve starting from there. Off, or with " +
             "no character found, the maze sits on this object as before.")]
    public bool startAtCharacter = true;

    [Tooltip("When starting at the character, snap the walls to whole cells from " +
             "this object's origin (Grid3D's lines, when the cell sizes match) " +
             "instead of centring the start cell on the character. Off by " +
             "default: a zeroed character stands exactly on a grid line, so " +
             "snapping puts a wall corner straight through them.")]
    public bool snapToGridLines = false;

    [Tooltip("Centre the maze on this object instead of growing out of one " +
             "corner. Only used when not starting at the character.")]
    public bool centerOnOrigin = true;

    [Tooltip("Open a single gap in the outer wall, at the edge cell furthest " +
             "from the start by walking distance.")]
    public bool openExit = true;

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

        if (character == null)
        {
            var positioner = FindObjectOfType<GpsPositioner>();
            if (positioner != null)
                character = positioner.transform;
        }

        Vector2Int start;
        Vector3 origin;
        if (startAtCharacter && character != null)
        {
            start = new Vector2Int(width / 2, height / 2);
            origin = OriginAround(character.position, start);
        }
        else
        {
            start = Vector2Int.zero;
            origin = centerOnOrigin
                ? new Vector3(-width * cellSize * 0.5f, 0f, -height * cellSize * 0.5f)
                : Vector3.zero;
        }

        Carve(hWall, vWall, start);

        if (openExit)
            OpenExit(hWall, vWall, start);

        BuildWalls(hWall, vWall, origin);
    }

    // Local-space corner of cell (0,0) that puts the character inside the
    // start cell. Only X/Z follow the character: the walls stay standing on
    // this object's floor height rather than riding GPS altitude.
    private Vector3 OriginAround(Vector3 worldPos, Vector2Int start)
    {
        Vector3 local = transform.InverseTransformPoint(worldPos);

        float cornerX, cornerZ;
        if (snapToGridLines)
        {
            cornerX = Mathf.Floor(local.x / cellSize) * cellSize;
            cornerZ = Mathf.Floor(local.z / cellSize) * cellSize;
        }
        else
        {
            cornerX = local.x - cellSize * 0.5f;
            cornerZ = local.z - cellSize * 0.5f;
        }

        return new Vector3(cornerX - start.x * cellSize, 0f, cornerZ - start.y * cellSize);
    }

    // Iterative rather than recursive: a 60x60 maze is 3600 cells deep in the
    // worst case, which is enough to be unkind to the stack.
    private void Carve(bool[,] hWall, bool[,] vWall, Vector2Int start)
    {
        // System.Random, not UnityEngine.Random, so a seed here is reproducible
        // and doesn't disturb global random state the rest of the game uses.
        var rng = new System.Random(seed);
        var visited = new bool[width, height];
        var stack = new Stack<Vector2Int>();
        var candidates = new List<Vector2Int>(4);

        visited[start.x, start.y] = true;
        stack.Push(start);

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

    // The exit goes on the edge cell with the longest walk from the start, so
    // the way out is the hardest place to reach rather than whichever edge
    // happens to be nearest. The maze is perfect - exactly one route to every
    // cell - so a plain breadth-first walk gives true path lengths.
    private void OpenExit(bool[,] hWall, bool[,] vWall, Vector2Int start)
    {
        var dist = new int[width, height];
        Fill(dist, -1);
        var queue = new Queue<Vector2Int>();
        dist[start.x, start.y] = 0;
        queue.Enqueue(start);

        Vector2Int exit = start;
        int best = -1;

        while (queue.Count > 0)
        {
            Vector2Int c = queue.Dequeue();
            int d = dist[c.x, c.y];

            bool onEdge = c.x == 0 || c.y == 0 || c.x == width - 1 || c.y == height - 1;
            if (onEdge && d > best)
            {
                best = d;
                exit = c;
            }

            // A neighbour is reachable when the wall between them is down.
            if (c.y + 1 < height && !hWall[c.x, c.y + 1]) Visit(c.x, c.y + 1, d);
            if (c.y - 1 >= 0 && !hWall[c.x, c.y]) Visit(c.x, c.y - 1, d);
            if (c.x + 1 < width && !vWall[c.x + 1, c.y]) Visit(c.x + 1, c.y, d);
            if (c.x - 1 >= 0 && !vWall[c.x, c.y]) Visit(c.x - 1, c.y, d);
        }

        void Visit(int x, int y, int d)
        {
            if (dist[x, y] >= 0) return;
            dist[x, y] = d + 1;
            queue.Enqueue(new Vector2Int(x, y));
        }

        // Knock out whichever outer wall that cell touches.
        if (exit.y == height - 1) hWall[exit.x, height] = false;
        else if (exit.y == 0) hWall[exit.x, 0] = false;
        else if (exit.x == width - 1) vWall[width, exit.y] = false;
        else vWall[0, exit.y] = false;

        ExitCell = exit;
        ExitDistance = best;
    }

    /// <summary>Cell the exit was opened in, from the last Generate.</summary>
    public Vector2Int ExitCell { get; private set; }

    /// <summary>Cells walked from the start to the exit, from the last Generate.</summary>
    public int ExitDistance { get; private set; }

    // Consecutive walls in a line become ONE long box rather than one box per
    // cell edge. That matters here beyond tidiness: SceneRecorder writes a line
    // of JSON per transform per tick, so a 10x10 maze left unmerged would add
    // ~220 objects to every recorded frame instead of ~40.
    private void BuildWalls(bool[,] hWall, bool[,] vWall, Vector3 origin)
    {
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

    private static void Fill<T>(T[,] array, T value)
    {
        for (int x = 0; x < array.GetLength(0); x++)
            for (int y = 0; y < array.GetLength(1); y++)
                array[x, y] = value;
    }
}
