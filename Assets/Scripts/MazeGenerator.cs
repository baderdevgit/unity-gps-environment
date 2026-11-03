using System;
using System.Collections.Generic;
using UnityEngine;

// Every option here produces a perfect maze (one route between any two
// cells) - they differ only in texture: corridor length, how often it
// branches, and whether there's a visible directional bias.
public enum MazeAlgorithm
{
    RecursiveBacktracker,
    Prims,
    Kruskals,
    Wilsons,
    HuntAndKill,
    BinaryTree,
    Sidewinder,
}

// Builds a perfect maze (exactly one route between any two cells) out of box
// colliders, using whichever MazeAlgorithm is picked. By default it's built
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
// Grid3D's lines. Every wall stays a DIRECT child of this object for that
// reason, even with several sections built.
//
// With extendOnExit on, walking onto the exit cell builds another section of
// the same size on the far side of the gap. Sections sit on a grid of their
// own, edge to edge, so one section's exit always lines up with the next one's
// entrance.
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

    [Tooltip("How the passages are carved. See MazeGenerator.Describe for what " +
             "each one looks like.")]
    public MazeAlgorithm algorithm = MazeAlgorithm.RecursiveBacktracker;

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

    [Tooltip("When the character reaches the exit cell, build another section " +
             "of maze beyond it. A green pad marks the cell. Always has an exit, " +
             "whatever Open Exit is set to.")]
    public bool extendOnExit = false;

    [Tooltip("Build on Start as well. Off by default - a maze generated in the " +
             "editor is saved with the scene, and would otherwise be rebuilt " +
             "over the top of itself on entering Play mode.")]
    public bool generateOnStart = false;

    [Tooltip("Left empty, walls keep the default cube material.")]
    public Material wallMaterial;

    private const string WallName = "MazeWall";
    private const string ExitPadName = "MazeExit";

    public int WallCount { get; private set; }
    public int SectionCount => _sections.Count;

    [Serializable]
    private class Section
    {
        public Vector2Int coord;
        public List<GameObject> walls = new List<GameObject>();
    }

    // All serialized so a maze generated in the editor can still extend once
    // Play mode starts - entering it reloads scripts and would lose these.
    [SerializeField, HideInInspector] private List<Section> _sections = new List<Section>();
    [SerializeField, HideInInspector] private Vector3 _baseOrigin;
    [SerializeField, HideInInspector] private int _builtWidth;
    [SerializeField, HideInInspector] private int _builtHeight;
    [SerializeField, HideInInspector] private float _builtCellSize;
    [SerializeField, HideInInspector] private int _sectionsBuilt;
    [SerializeField, HideInInspector] private bool _hasExit;
    [SerializeField, HideInInspector] private Vector2Int _exitSection;
    [SerializeField, HideInInspector] private Vector2Int _exitCell;
    [SerializeField, HideInInspector] private Vector2Int _exitSide;
    [SerializeField, HideInInspector] private GameObject _exitPad;

    private Section _building;
    private DataReceiver _receiver;

    // Makes the web page's Generate button work in a scene that was never given
    // a Maze object. Added at runtime, and last in the root list, so older
    // recordings' sibling-indexed paths still match (see MazeEditorWindow).
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureInScene()
    {
        if (FindObjectOfType<DataReceiver>() != null && FindObjectOfType<MazeGenerator>() == null)
            new GameObject("Maze").AddComponent<MazeGenerator>();
    }

    private void OnEnable()
    {
        _receiver = FindObjectOfType<DataReceiver>();
        if (_receiver != null)
        {
            _receiver.OnGenerateMazeRequested += HandleGenerateRequest;
            _receiver.OnClearMazeRequested += Clear;
            _receiver.OnMazeExtendChanged += HandleExtendChanged;
        }
    }

    private void OnDisable()
    {
        if (_receiver != null)
        {
            _receiver.OnGenerateMazeRequested -= HandleGenerateRequest;
            _receiver.OnClearMazeRequested -= Clear;
            _receiver.OnMazeExtendChanged -= HandleExtendChanged;
        }
    }

    private void HandleGenerateRequest(int requestedSeed, bool extend)
    {
        seed = requestedSeed;
        extendOnExit = extend;
        Generate();
    }

    private void HandleExtendChanged(bool extend) => extendOnExit = extend;

    private void Start()
    {
        ResolveCharacter();
        if (generateOnStart)
            Generate();
    }

    // Compares X/Z against the exit cell rather than using a physics trigger.
    // The character is a Rigidbody-less object moved by setting its transform,
    // which triggers don't reliably pick up, and its height follows GPS altitude
    // when useAltitude is on. This also keeps working during a replay.
    private void Update()
    {
        // This maze is hidden while a replay shows its own recorded one, so it
        // mustn't reappear or extend on the replayed character's position.
        if (ReplaySystem.ScenePlayback.HasRecordedGeometry)
            return;

        if (_exitPad != null && _exitPad.activeSelf != extendOnExit)
            _exitPad.SetActive(extendOnExit);

        if (!extendOnExit || !_hasExit || character == null)
            return;

        Vector3 local = transform.InverseTransformPoint(character.position);
        Vector3 corner = SectionOrigin(_exitSection)
            + new Vector3(_exitCell.x * _builtCellSize, 0f, _exitCell.y * _builtCellSize);

        if (local.x >= corner.x && local.x < corner.x + _builtCellSize &&
            local.z >= corner.z && local.z < corner.z + _builtCellSize)
        {
            Extend();
        }
    }

    private void ResolveCharacter()
    {
        if (character != null)
            return;

        var positioner = FindObjectOfType<GpsPositioner>();
        if (positioner != null)
            character = positioner.transform;
    }

    private Vector3 SectionOrigin(Vector2Int coord) => _baseOrigin + new Vector3(
        coord.x * _builtWidth * _builtCellSize, 0f, coord.y * _builtHeight * _builtCellSize);

    public void Generate()
    {
        Clear();

        if (width < 1 || height < 1)
        {
            Debug.LogWarning($"{name}: maze needs to be at least 1x1 cells.", this);
            return;
        }

        ResolveCharacter();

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

        _baseOrigin = origin;
        _builtWidth = width;
        _builtHeight = height;
        _builtCellSize = cellSize;

        BuildSection(Vector2Int.zero, start, Vector2Int.zero);
    }

    // Builds the section beyond the current exit. The new section's start cell
    // is the one directly across the gap.
    private void Extend()
    {
        // Sections have to tile, so any sliders moved since Generate wait for
        // the next Generate rather than applying partway through a maze.
        width = _builtWidth;
        height = _builtHeight;
        cellSize = _builtCellSize;

        Vector2Int next = _exitSection + _exitSide;
        Vector2Int start = _exitCell;
        if (_exitSide.x > 0) start.x = 0;
        else if (_exitSide.x < 0) start.x = width - 1;
        else if (_exitSide.y > 0) start.y = 0;
        else start.y = height - 1;

        // OpenExit avoids taken spots, so this only happens if the path has
        // boxed itself in with every side taken. Building over the old section
        // beats leaving the player sealed inside the new one.
        int taken = _sections.FindIndex(s => s.coord == next);
        if (taken >= 0)
        {
            foreach (var wall in _sections[taken].walls)
                DestroyObject(wall);
            WallCount -= _sections[taken].walls.Count;
            _sections.RemoveAt(taken);
        }

        BuildSection(next, start, -_exitSide);
    }

    // entrySide is the outer wall to open at the start cell, or zero for none.
    private void BuildSection(Vector2Int coord, Vector2Int start, Vector2Int entrySide)
    {
        // hWall[x, y] is the wall running along X on the south edge of cell
        // (x, y), so y goes one past the top row. vWall[x, y] is the wall
        // running along Z on the west edge, so x goes one past the last column.
        var hWall = new bool[width, height + 1];
        var vWall = new bool[width + 1, height];
        Fill(hWall, true);
        Fill(vWall, true);

        // Offset per section so each one differs, while the first still matches
        // the seed alone and a whole run stays reproducible.
        Carve(hWall, vWall, start, unchecked(seed + _sectionsBuilt * 7919));
        _sectionsBuilt++;

        _building = new Section { coord = coord };
        _sections.Add(_building);

        if (entrySide != Vector2Int.zero)
            OpenOuterWall(hWall, vWall, start, entrySide);

        if (_exitPad != null)
            DestroyObject(_exitPad);
        _hasExit = false;

        if (openExit || extendOnExit)
            OpenExit(hWall, vWall, start, coord);

        Vector3 origin = SectionOrigin(coord);
        BuildWalls(hWall, vWall, origin);

        if (_hasExit)
            PlaceExitPad(origin);

        _building = null;
    }

    private void OpenOuterWall(bool[,] hWall, bool[,] vWall, Vector2Int cell, Vector2Int side)
    {
        if (side.y > 0) hWall[cell.x, height] = false;
        else if (side.y < 0) hWall[cell.x, 0] = false;
        else if (side.x > 0) vWall[width, cell.y] = false;
        else vWall[0, cell.y] = false;
    }

    private void PlaceExitPad(Vector3 origin)
    {
        _exitPad = GameObject.CreatePrimitive(PrimitiveType.Cube);
        _exitPad.name = ExitPadName;
        StyleExitPad(_exitPad);
        _exitPad.AddComponent<ReplaySystem.ReplayGeometry>().kind = ReplaySystem.ReplayGeometry.MazeExit;
        _exitPad.transform.SetParent(transform, false);
        _exitPad.transform.localPosition = origin + new Vector3(
            (_exitCell.x + 0.5f) * cellSize, 0.01f, (_exitCell.y + 0.5f) * cellSize);
        _exitPad.transform.localScale = new Vector3(cellSize * 0.8f, 0.02f, cellSize * 0.8f);

        _exitPad.SetActive(extendOnExit);
    }

    // Marks the exit cell. Purely visual, so no collider - it would otherwise
    // be something for projectiles to hit and ColliderOutline to draw.
    public static void StyleExitPad(GameObject pad)
    {
        pad.GetComponent<Collider>().enabled = false;

        // A property block rather than a new material, which would leak one per
        // section when generated in edit mode.
        var block = new MaterialPropertyBlock();
        block.SetColor("_BaseColor", new Color(0.15f, 0.8f, 0.35f));
        pad.GetComponent<MeshRenderer>().SetPropertyBlock(block);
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

    // One-line summary of each algorithm, shown under the dropdown in the
    // Maze Generator window.
    public static string Describe(MazeAlgorithm a)
    {
        switch (a)
        {
            case MazeAlgorithm.RecursiveBacktracker:
                return "Long, winding corridors with few branches. Easy to follow, long to walk.";
            case MazeAlgorithm.Prims:
                return "Grows outward from the start. Lots of short dead ends and branching; feels 'busy'.";
            case MazeAlgorithm.Kruskals:
                return "Joins random pieces together. Many short dead ends, evenly spread, no obvious direction.";
            case MazeAlgorithm.Wilsons:
                return "Uniform - every possible maze equally likely, so no bias at all. Slow to start on big mazes.";
            case MazeAlgorithm.HuntAndKill:
                return "Like the backtracker, but restarts by scanning rows. Long corridors, slightly more branching.";
            case MazeAlgorithm.BinaryTree:
                return "Fast but biased: a clear run along the north and east edges, and a diagonal grain.";
            case MazeAlgorithm.Sidewinder:
                return "Biased: an open corridor along the north edge, and passages that run mostly north-south.";
            default:
                return "";
        }
    }

    // The walls being carved and the seeded generator, held for the length of
    // one Carve so each algorithm doesn't have to pass them around.
    private bool[,] _h, _v;
    private System.Random _rng;
    private readonly List<Vector2Int> _neighbours = new List<Vector2Int>(4);

    private void Carve(bool[,] hWall, bool[,] vWall, Vector2Int start, int carveSeed)
    {
        _h = hWall;
        _v = vWall;
        // System.Random, not UnityEngine.Random, so a seed here is reproducible
        // and doesn't disturb global random state the rest of the game uses.
        _rng = new System.Random(carveSeed);

        switch (algorithm)
        {
            case MazeAlgorithm.Prims: CarvePrims(start); break;
            case MazeAlgorithm.Kruskals: CarveKruskals(); break;
            case MazeAlgorithm.Wilsons: CarveWilsons(start); break;
            case MazeAlgorithm.HuntAndKill: CarveHuntAndKill(start); break;
            case MazeAlgorithm.BinaryTree: CarveBinaryTree(); break;
            case MazeAlgorithm.Sidewinder: CarveSidewinder(); break;
            default: CarveBacktracker(start); break;
        }

        _h = _v = null;
    }

    // Iterative rather than recursive: a 60x60 maze is 3600 cells deep in the
    // worst case, which is enough to be unkind to the stack.
    private void CarveBacktracker(Vector2Int start)
    {
        var visited = new bool[width, height];
        var stack = new Stack<Vector2Int>();

        visited[start.x, start.y] = true;
        stack.Push(start);

        while (stack.Count > 0)
        {
            Vector2Int c = stack.Peek();
            Neighbours(c, visited, false);

            // Dead end - back up and look for somewhere else to branch from.
            if (_neighbours.Count == 0)
            {
                stack.Pop();
                continue;
            }

            Vector2Int n = _neighbours[_rng.Next(_neighbours.Count)];
            Connect(c, n);
            visited[n.x, n.y] = true;
            stack.Push(n);
        }
    }

    // Cell-based Prim's: keep a frontier of cells touching the maze, pull one
    // out at random and join it to a random maze cell beside it.
    private void CarvePrims(Vector2Int start)
    {
        var inMaze = new bool[width, height];
        var queued = new bool[width, height];
        var frontier = new List<Vector2Int>();

        void Add(Vector2Int c)
        {
            inMaze[c.x, c.y] = true;
            Neighbours(c, inMaze, false);
            foreach (var n in _neighbours)
            {
                if (queued[n.x, n.y]) continue;
                queued[n.x, n.y] = true;
                frontier.Add(n);
            }
        }

        Add(start);
        while (frontier.Count > 0)
        {
            // Swap-remove: order doesn't matter, since the pick is random.
            int i = _rng.Next(frontier.Count);
            Vector2Int f = frontier[i];
            frontier[i] = frontier[frontier.Count - 1];
            frontier.RemoveAt(frontier.Count - 1);

            Neighbours(f, inMaze, true);
            Connect(f, _neighbours[_rng.Next(_neighbours.Count)]);
            Add(f);
        }
    }

    // Every interior wall in random order; knock one down whenever the cells
    // either side aren't already connected. Union-find tracks connectedness.
    private void CarveKruskals()
    {
        var edges = new List<(Vector2Int a, Vector2Int b)>();
        for (int x = 0; x < width; x++)
        for (int y = 0; y < height; y++)
        {
            if (x + 1 < width) edges.Add((new Vector2Int(x, y), new Vector2Int(x + 1, y)));
            if (y + 1 < height) edges.Add((new Vector2Int(x, y), new Vector2Int(x, y + 1)));
        }
        Shuffle(edges);

        var parent = new int[width * height];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;

        int Find(int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]]; // path halving
                i = parent[i];
            }
            return i;
        }

        foreach (var (a, b) in edges)
        {
            int ra = Find(a.y * width + a.x);
            int rb = Find(b.y * width + b.x);
            if (ra == rb) continue;
            parent[ra] = rb;
            Connect(a, b);
        }
    }

    // Loop-erased random walks: wander from an unvisited cell until hitting the
    // maze, then carve the walk with its loops cut out. Remembering only the
    // last direction left from each cell is what erases the loops - revisiting
    // a cell just overwrites its exit.
    private void CarveWilsons(Vector2Int start)
    {
        var inMaze = new bool[width, height];
        var next = new Vector2Int[width, height];
        var all = new bool[width, height]; // never set - Neighbours with "everything unvisited"
        inMaze[start.x, start.y] = true;

        var order = new List<Vector2Int>(width * height);
        for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
                order.Add(new Vector2Int(x, y));
        Shuffle(order);

        foreach (var origin in order)
        {
            if (inMaze[origin.x, origin.y]) continue;

            Vector2Int c = origin;
            while (!inMaze[c.x, c.y])
            {
                Neighbours(c, all, false);
                Vector2Int n = _neighbours[_rng.Next(_neighbours.Count)];
                next[c.x, c.y] = n;
                c = n;
            }

            c = origin;
            while (!inMaze[c.x, c.y])
            {
                inMaze[c.x, c.y] = true;
                Connect(c, next[c.x, c.y]);
                c = next[c.x, c.y];
            }
        }
    }

    // Random walk until stuck, then "hunt" row by row for an unvisited cell
    // next to the maze, join it on and walk again from there.
    private void CarveHuntAndKill(Vector2Int start)
    {
        var visited = new bool[width, height];
        visited[start.x, start.y] = true;
        Vector2Int? current = start;

        while (current.HasValue)
        {
            Vector2Int c = current.Value;
            Neighbours(c, visited, false);
            if (_neighbours.Count > 0)
            {
                Vector2Int n = _neighbours[_rng.Next(_neighbours.Count)];
                Connect(c, n);
                visited[n.x, n.y] = true;
                current = n;
                continue;
            }

            current = null;
            for (int y = 0; y < height && !current.HasValue; y++)
            for (int x = 0; x < width && !current.HasValue; x++)
            {
                if (visited[x, y]) continue;
                var cell = new Vector2Int(x, y);
                Neighbours(cell, visited, true);
                if (_neighbours.Count == 0) continue;

                Connect(cell, _neighbours[_rng.Next(_neighbours.Count)]);
                visited[x, y] = true;
                current = cell;
            }
        }
    }

    // Each cell knocks out its north or east wall at random. The top row and
    // right column can only go one way, hence the two straight edge corridors.
    private void CarveBinaryTree()
    {
        for (int x = 0; x < width; x++)
        for (int y = 0; y < height; y++)
        {
            bool canNorth = y + 1 < height;
            bool canEast = x + 1 < width;
            if (!canNorth && !canEast) continue;

            bool north = canNorth && (!canEast || _rng.Next(2) == 0);
            var c = new Vector2Int(x, y);
            Connect(c, north ? new Vector2Int(x, y + 1) : new Vector2Int(x + 1, y));
        }
    }

    // Row by row, build runs eastward; when a run closes, one random cell in it
    // opens north. The top row is a single run, since it has no north.
    private void CarveSidewinder()
    {
        for (int y = 0; y < height; y++)
        {
            int runStart = 0;
            for (int x = 0; x < width; x++)
            {
                bool topRow = y + 1 >= height;
                bool lastCol = x + 1 >= width;
                bool closeRun = lastCol || (!topRow && _rng.Next(2) == 0);

                if (closeRun)
                {
                    if (!topRow)
                    {
                        int pick = _rng.Next(runStart, x + 1);
                        Connect(new Vector2Int(pick, y), new Vector2Int(pick, y + 1));
                    }
                    runStart = x + 1;
                }
                else
                {
                    Connect(new Vector2Int(x, y), new Vector2Int(x + 1, y));
                }
            }
        }
    }

    // Fills _neighbours with the in-bounds neighbours of c whose flag matches
    // wanted - unvisited ones for carving into, visited ones for joining onto.
    private void Neighbours(Vector2Int c, bool[,] flags, bool wanted)
    {
        _neighbours.Clear();
        if (c.y + 1 < height && flags[c.x, c.y + 1] == wanted) _neighbours.Add(new Vector2Int(c.x, c.y + 1));
        if (c.y - 1 >= 0 && flags[c.x, c.y - 1] == wanted) _neighbours.Add(new Vector2Int(c.x, c.y - 1));
        if (c.x + 1 < width && flags[c.x + 1, c.y] == wanted) _neighbours.Add(new Vector2Int(c.x + 1, c.y));
        if (c.x - 1 >= 0 && flags[c.x - 1, c.y] == wanted) _neighbours.Add(new Vector2Int(c.x - 1, c.y));
    }

    // Knock out the one wall two adjacent cells share.
    private void Connect(Vector2Int c, Vector2Int n)
    {
        if (n.y > c.y) _h[c.x, c.y + 1] = false;
        else if (n.y < c.y) _h[c.x, c.y] = false;
        else if (n.x > c.x) _v[c.x + 1, c.y] = false;
        else _v[c.x, c.y] = false;
    }

    private void Shuffle<T>(List<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = _rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    // The exit goes on the edge cell with the longest walk from the start, so
    // the way out is the hardest place to reach rather than whichever edge
    // happens to be nearest. The maze is perfect - exactly one route to every
    // cell - so a plain breadth-first walk gives true path lengths.
    //
    // Only edges with no section beyond them count, so a run of sections can't
    // double back into itself, unless every side is taken.
    private void OpenExit(bool[,] hWall, bool[,] vWall, Vector2Int start, Vector2Int coord)
    {
        var dist = new int[width, height];
        Fill(dist, -1);
        var queue = new Queue<Vector2Int>();
        dist[start.x, start.y] = 0;
        queue.Enqueue(start);

        Vector2Int[] sides = { Vector2Int.up, Vector2Int.down, Vector2Int.right, Vector2Int.left };
        var sideFree = new bool[sides.Length];
        for (int i = 0; i < sides.Length; i++)
        {
            Vector2Int beyond = coord + sides[i];
            sideFree[i] = !_sections.Exists(s => s.coord == beyond);
        }

        Vector2Int exit = start, exitSide = Vector2Int.up;
        int best = -1;
        bool bestFree = false;

        while (queue.Count > 0)
        {
            Vector2Int c = queue.Dequeue();
            int d = dist[c.x, c.y];

            for (int i = 0; i < sides.Length; i++)
            {
                Vector2Int outward = c + sides[i];
                bool onThisEdge = outward.x < 0 || outward.y < 0 || outward.x >= width || outward.y >= height;
                if (!onThisEdge) continue;

                bool better = sideFree[i] == bestFree ? d > best : sideFree[i];
                if (!better) continue;

                best = d;
                bestFree = sideFree[i];
                exit = c;
                exitSide = sides[i];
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

        OpenOuterWall(hWall, vWall, exit, exitSide);

        _hasExit = true;
        _exitSection = coord;
        _exitCell = exit;
        _exitSide = exitSide;
        ExitDistance = best;
    }

    /// <summary>Cell the exit was opened in, within its section.</summary>
    public Vector2Int ExitCell => _exitCell;

    /// <summary>Cells walked from the section's start to its exit.</summary>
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
        wall.AddComponent<ReplaySystem.ReplayGeometry>().kind = ReplaySystem.ReplayGeometry.MazeWall;
        _building.walls.Add(wall);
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
            if (child.name == WallName || child.name == ExitPadName)
                doomed.Add(child.gameObject);
        }

        foreach (var wall in doomed)
            DestroyObject(wall);

        WallCount = 0;
        _sections.Clear();
        _sectionsBuilt = 0;
        _hasExit = false;
    }

    private static void DestroyObject(GameObject go)
    {
        if (Application.isPlaying) Destroy(go);
        else DestroyImmediate(go);
    }

    private static void Fill<T>(T[,] array, T value)
    {
        for (int x = 0; x < array.GetLength(0); x++)
            for (int y = 0; y < array.GetLength(1); y++)
                array[x, y] = value;
    }
}
