using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Tests;

internal static class GeometryTests
{
    // Layout of the Factory visual meshes: Float32 position, Float16x4 normal/tangent, UNorm8 colour, Float32 UV0.
    internal static readonly VertexLayout GameLayout = new(new[]
    {
        new VertexAttribute(VertexSlot.Position, VertexFormat.Float32, 3, 0, 0),
        new VertexAttribute(VertexSlot.Normal, VertexFormat.Float16, 4, 0, 12),
        new VertexAttribute(VertexSlot.Tangent, VertexFormat.Float16, 4, 0, 20),
        new VertexAttribute(VertexSlot.Color, VertexFormat.UNorm8, 4, 0, 28),
        new VertexAttribute(VertexSlot.TexCoord0, VertexFormat.Float32, 2, 0, 32),
    });

    // Wall frame as for the hall wall: normal +X, u = +Z, v = +Y, first face at x = 0.
    private static readonly WallFrame Frame = new(new Vec3(0, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 0, 1), new Vec3(0, 1, 0));

    public static void Run()
    {
        Check(new[] { "Ural_280_LOD0", "Ural_280_BALLISTIC_metalthin", "kamaz4310", "truck_door", "BTR-82" }
            .All(SurfacePolicy.Vehicle), "vehicle render and physics names");
        Check(!new[] { "structural", "carpet", "Car_liquid_01_LOD0", "car_park_wall", "office_floor", "vanity", "wall_tank" }.Any(SurfacePolicy.Vehicle),
            "unrelated geometry stays eligible");
        Check(SurfacePolicy.LightingVolume("Factory_office_stencil_LOD0") &&
            !SurfacePolicy.LightingVolume("Area_02_inside_wall_D_SHADOW_LOD0"), "lighting volume stays distinct from caster");
        Codecs();
        Layouts();
        Polygons();
        RectangleCut();
        IrregularCut();
        HoleOnGridLines();
        SlabAndStraddle();
        RimsCloseTheWall();
        RimsStopAtTheWallEnd();
        NearlyLevelFloorFrame();
        SeveralHoles();
        TransformedMesh();
        State();
    }

    private static void Codecs()
    {
        foreach (var value in new[] { 0f, 1f, -1f, 0.5f, 0.333f, -0.7071f, 65504f, 1e-5f })
        {
            var half = VertexCodec.FloatToHalf(value);
            var back = VertexCodec.HalfToFloat(half);
            Check(Math.Abs(back - value) <= Math.Abs(value) * 1e-3 + 1e-7, "half: round trip " + value);
            Check(VertexCodec.FloatToHalf(back) == half, "half: re-encoding a decoded half is stable for " + value);
        }
        Check(VertexCodec.FloatToHalf(1e6f) == 0x7C00, "half: overflow saturates to infinity");
        var bytes = new byte[4];
        VertexCodec.Write(bytes, 0, VertexFormat.UNorm8, 0.5f);
        Check(bytes[0] == 128, "unorm8: 0.5 rounds to 128");
        VertexCodec.Write(bytes, 0, VertexFormat.SNorm16, -1f);
        Check(VertexCodec.Read(bytes, 0, VertexFormat.SNorm16) == -1f, "snorm16: -1 round trip");
        VertexCodec.Write(bytes, 0, VertexFormat.Float32, 37.094f);
        Check(VertexCodec.Read(bytes, 0, VertexFormat.Float32) == 37.094f, "float32: bit-exact");
    }

    private static void Layouts()
    {
        Check(GameLayout.Strides[0] == 40, "layout: Factory stride is 40 bytes");
        Check(Throws<NotSupportedException>(() => new VertexLayout(new[]
        {
            new VertexAttribute(VertexSlot.Position, VertexFormat.Float32, 3, 0, 0),
            new VertexAttribute(VertexSlot.Normal, VertexFormat.Float32, 3, 0, 16),
        })), "layout: gaps (not Unity's packing) rejected");
        // metall_rust01_LOD1 stores UV0 before the tangent (half-float normal with flags).
        var reordered = new VertexLayout(new[]
        {
            new VertexAttribute(VertexSlot.Position, VertexFormat.Float32, 3, 0, 0),
            new VertexAttribute(VertexSlot.Normal, VertexFormat.Float16, 4, 0, 12),
            new VertexAttribute(VertexSlot.Tangent, VertexFormat.Float16, 4, 0, 28),
            new VertexAttribute(VertexSlot.TexCoord0, VertexFormat.Float32, 2, 0, 20),
        });
        var packed = reordered.Packed();
        Check(!reordered.UnityOrder && reordered.Strides[0] == 36 && packed.UnityOrder && packed.Find(VertexSlot.Tangent)!.Value.Offset == 20
            && packed.Find(VertexSlot.TexCoord0)!.Value.Offset == 28, "layout: attributes in another order are accepted and repacked in slot order");
        var twoStreams = new VertexLayout(new[]
        {
            new VertexAttribute(VertexSlot.Position, VertexFormat.Float32, 3, 0, 0),
            new VertexAttribute(VertexSlot.TexCoord0, VertexFormat.Float16, 2, 1, 0),
        });
        Check(twoStreams.StreamOffsets(3)[1] == 48, "layout: second stream starts 16-byte aligned");
        Check(twoStreams.SerializedSize(3) == 60, "layout: serialized size has no trailing padding");
    }

    private static void Polygons()
    {
        var square = ConvexPolygon2.Rectangle(0, 2, 0, 2);
        Check(Near(square.Area, 4, 1e-12), "polygon: rectangle area");
        Check(square.Contains(new Point2(1, 1)) && !square.Contains(new Point2(3, 1)), "polygon: contains");
        Check(Throws<ArgumentException>(() => new ConvexPolygon2(new[] { new Point2(0, 0), new Point2(0, 1), new Point2(1, 0) })), "polygon: clockwise rejected");
        Check(Throws<ArgumentException>(() => new ConvexPolygon2(new[] { new Point2(0, 0), new Point2(2, 0), new Point2(1, 0.2), new Point2(2, 2), new Point2(0, 2) })),
            "polygon: concave rejected");
        var clipped = square.Intersect(ConvexPolygon2.Rectangle(1, 3, 1, 3));
        Check(clipped != null && Near(clipped.Area, 1, 1e-12), "polygon: intersection area");
        Check(square.Intersect(ConvexPolygon2.Rectangle(5, 6, 5, 6)) == null, "polygon: disjoint intersection is empty");
        var random = new Random(7);
        Point2 Corner() => new(random.NextDouble() * 4 - 1, random.NextDouble() * 4 - 1);
        var worst = 0.0;
        for (var n = 0; n < 2000; n++)
        {
            Point2 a = Corner(), b = Corner(), c = Corner();
            if ((b - a).Cross(c - a) < 0) (b, c) = (c, b);
            if ((b - a).Cross(c - a) < 1e-6) continue;
            var exact = new ConvexPolygon2(new[] { a, b, c }).Intersect(square)?.Area ?? 0;
            worst = Math.Max(worst, Math.Abs(square.OverlapArea(a, b, c) - exact));
        }
        Check(worst < 1e-8, "polygon: overlap area equals the intersection's");
        var hull = ConvexPolygon2.Hull(new[] { new Point2(0, 0), new Point2(1, 0), new Point2(1, 1), new Point2(0, 1), new Point2(0.5, 0.5), new Point2(0.5, 0) });
        Check(hull != null && hull.Count == 4 && Near(hull.Area, 1, 1e-12), "polygon: hull drops interior and collinear points");
    }

    private static void RectangleCut()
    {
        var wall = GridWall(-2, 2, 0, 3, 16, 12, 0, faceNegativeX: true);
        var hole = ConvexPolygon2.Rectangle(-0.4, 0.35, 0.03, 2.05);
        var cut = HoleCutter.Cut(wall, Affine.Identity, Spec(hole));
        var mesh = cut.Mesh;
        var totalBefore = MeshChecks.Area(wall, Affine.Identity);
        var totalAfter = MeshChecks.Area(mesh, Affine.Identity);
        Check(Near(totalAfter, totalBefore - hole.Area, 1e-6), "cut: area outside the hole preserved, hole area removed");
        Check(MeshChecks.Area(mesh, Affine.Identity, c => hole.Contains(Frame.Project(c), -1e-6)) < 1e-9, "cut: nothing left inside the hole");
        Check(cut.Stats.Clipped > 0 && cut.Stats.Removed > 0, "cut: clipped and removed triangles");
        Check(Near(cut.Stats.RemovedArea, hole.Area, 1e-6), "cut: removed area reported");
        CheckCrackFree(mesh, hole, -2, 2, 0, 3, "cut");
        CheckWinding(mesh, new Vec3(-1, 0, 0), "cut");
        CheckAttributes(mesh, "cut");
        CheckUntouched(wall, cut, hole, "cut");
        Check(cut.Boundary.Count >= 4, "cut: boundary vertices recorded");
        foreach (var b in cut.Boundary)
            if (Math.Abs(hole.Signed(b.Edge, Frame.Project(mesh.Position(b.Vertex)))) > 1e-4) { Check(false, "cut: boundary vertex off the outline"); break; }
        Check(!MeshChecks.Raycast(mesh, Affine.Identity, new Vec3(-1, 1, 0), new Vec3(1, 0, 0), 2, true, out _), "cut: ray through the hole misses");
        Check(MeshChecks.Raycast(mesh, Affine.Identity, new Vec3(-1, 1, 1), new Vec3(1, 0, 0), 2, true, out var d) && Near(d, 1, 1e-6), "cut: ray beside the hole hits the face");
        Check(!MeshChecks.Raycast(mesh, Affine.Identity, new Vec3(1, 1, 1), new Vec3(-1, 0, 0), 2, true, out _), "cut: back face not hit (one-sided like EFT)");
        var again = HoleCutter.Cut(wall, Affine.Identity, Spec(hole));
        Check(SameMesh(cut.Mesh, again.Mesh), "cut: deterministic");
    }

    private static void IrregularCut()
    {
        var wall = GridWall(-2, 2, 0, 3, 7, 5, 0, faceNegativeX: true);
        var hull = ConvexPolygon2.Hull(DamagePolygon.Points(new Point2(0.1, 1.3), 0.9, 14, 0.18, 12345UL))!;
        var simplified = hull.Simplified(0.03);
        var shortest = double.MaxValue;
        for (var edge = 0; edge < simplified.Count; edge++) shortest = Math.Min(shortest, (simplified[(edge + 1) % simplified.Count] - simplified[edge]).Length);
        Check(shortest >= 0.03 && simplified.Area <= hull.Area && simplified.Area > hull.Area * 0.98, "polygon: simplified keeps convex shape without short edges");
        var cut = HoleCutter.Cut(wall, Affine.Identity, Spec(hull));
        Check(Near(MeshChecks.Area(cut.Mesh, Affine.Identity), 12 - hull.Area, 1e-6), "irregular: area conserved");
        CheckCrackFree(cut.Mesh, hull, -2, 2, 0, 3, "irregular");
        CheckWinding(cut.Mesh, new Vec3(-1, 0, 0), "irregular");
        CheckAttributes(cut.Mesh, "irregular");
        var slivers = 0;
        foreach (var subMesh in cut.Mesh.SubMeshes)
            for (var at = 0; at < subMesh.Count; at += 3)
            {
                var a = cut.Mesh.Position(subMesh[at]);
                var area = (cut.Mesh.Position(subMesh[at + 1]) - a).Cross(cut.Mesh.Position(subMesh[at + 2]) - a).Length / 2;
                if (area < 1e-14) slivers++;
            }
        Check(slivers == 0, "irregular: no degenerate triangles (" + slivers + ")");
    }

    private static void HoleOnGridLines()
    {
        var wall = GridWall(-2, 2, 0, 2, 4, 2, 0, faceNegativeX: true);
        var hole = ConvexPolygon2.Rectangle(-1, 1, 0, 1);
        var cut = HoleCutter.Cut(wall, Affine.Identity, Spec(hole));
        Check(Near(MeshChecks.Area(cut.Mesh, Affine.Identity), 8 - 2, 1e-9), "grid-aligned: exact area");
        Check(cut.Stats.VerticesAdded == 0, "grid-aligned: no vertices added (" + cut.Stats.VerticesAdded + ")");
        CheckCrackFree(cut.Mesh, hole, -2, 2, 0, 2, "grid-aligned");
    }

    private static void SlabAndStraddle()
    {
        var mesh = GridWall(-2, 2, 0, 3, 2, 2, 0.6, faceNegativeX: true); // face outside the slab (0..0.3)
        var hole = ConvexPolygon2.Rectangle(-0.5, 0.5, 0.5, 2);
        var cut = HoleCutter.Cut(mesh, Affine.Identity, Spec(hole));
        Check(!cut.Changed && SameMesh(cut.Mesh, mesh), "slab: faces outside the wall slab untouched");

        var floor = TriangleMesh(new Vec3(-1, 1, -1), new Vec3(1, 1, -1), new Vec3(0, 1, 1));
        var floorCut = HoleCutter.Cut(floor, Affine.Identity, Spec(hole));
        Check(!floorCut.Changed && floorCut.Stats.Straddling == 1, "slab: straddling triangle kept and reported");

        var patch = ContactPatch.Create("test", new Vec3(0, 0, 0), new Vec3(1, 0, 0), 0.15);
        MeshData Face(double x) => TriangleMesh(new Vec3(x, -1, -1), new Vec3(x, 1, -1), new Vec3(x, 0, 1));
        var target = new SurgeryPart("target", PartRole.BallisticCollider, 0, Face(0), Affine.Identity);
        var front = new SurgeryPart("paint", PartRole.Visual, 0, Face(0.01), Affine.Identity);
        var distant = new SurgeryPart("next room", PartRole.Visual, 1, Face(2), Affine.Identity);
        WallFitResult Probe(string material, int primary) =>
            ContactPatch.Fit(patch, new[] { target, front, distant }, new[] { "a", "a", "b" },
                new[] { material, null, null }, new[] { null, "wood", "metal" }, primary, true);
        var nearby = new SurgeryPart("floor", PartRole.Visual, 1, Face(0.02), Affine.Identity);
        var clutter = ContactPatch.Fit(patch, new[] { target, front, nearby }, new[] { "bag", "bag", "room" },
            new[] { "wood", null, null }, new[] { null, "wood", "concrete" }, 0);
        Check(clutter.Ok && clutter.Selected.SequenceEqual(new[] { true, true, false }) && clutter.Definition.Shells.Count == 1,
            "a sparse prop hit cannot gouge an adjacent floor");
        var gate = new SurgeryPart("gate", PartRole.BallisticCollider, 1, Face(0.05), Affine.Identity);
        var gateLeaf = new SurgeryPart("gate leaf", PartRole.Visual, 1, Face(0.06), Affine.Identity);
        var harder = ContactPatch.Fit(patch, new[] { target, front, gate, gateLeaf }, new[] { "beam", "beam", "gate", "gate" },
            new[] { "Wood", null, "MetalThick", null }, new[] { null, "wood", null, "metal" }, 0);
        Check(harder.Ok && harder.Selected.SequenceEqual(new[] { true, true, false, false }) && harder.Definition.Shells.Count == 1,
            "a contact keeps a harder neighbouring object whole");
        // Admin office floor: plaster covering, the concrete ceiling of the room below 14 cm under it.
        var floorPatch = ContactPatch.Create("test", new Vec3(0, 0, 0), new Vec3(0, -1, 0), 0.14);
        MeshData Level(double y) => TriangleMesh(new Vec3(-1, y, -1), new Vec3(1, y, -1), new Vec3(0, y, 1));
        var stacked = ContactPatch.Fit(floorPatch,
            new[] { new SurgeryPart("covering", PartRole.BallisticCollider, 0, Level(0), Affine.Identity),
                new SurgeryPart("covering skin", PartRole.Visual, 0, Level(-0.005), Affine.Identity),
                new SurgeryPart("ceiling below", PartRole.BallisticCollider, 1, Level(-0.14), Affine.Identity) },
            new[] { "floor", "floor", "shower" }, new[] { "GenericSoft", null, "Concrete" }, new string?[] { null, "plaster", null }, 0);
        Check(stacked.Ok && stacked.Material == WallMaterials.Concrete && stacked.Selected[2],
            "a floor over a harder layer is as hard as that layer and keeps it in the cut");
        var slab = ContactPatch.Fit(floorPatch,
            new[] { new SurgeryPart("covering", PartRole.BallisticCollider, 0, Level(0), Affine.Identity),
                new SurgeryPart("covering skin", PartRole.Visual, 0, Level(-0.005), Affine.Identity),
                new SurgeryPart("ceiling below", PartRole.BallisticCollider, 1, Level(-0.14), Affine.Identity),
                new SurgeryPart("ceiling skin", PartRole.Visual, 1, Level(-0.14), Affine.Identity) },
            new[] { "floor", "floor", "shower", "shower" }, new[] { "Wood", null, "Concrete", null }, new string?[] { null, "wood", null, "concrete" }, 0);
        Check(slab.Ok && slab.Material == WallMaterials.Concrete && !slab.Definition.VolumeCut && slab.Definition.FullColliderRims,
            "a covering over a measured slab is cut as one slab with closed edges");
        // A fence cloth ending 0.9 m under the contact: the patch must not reach past it to the ground.
        var cloth = TriangleMesh(new Vec3(0, -0.9, -1.2), new Vec3(0, -0.9, 1.2), new Vec3(0, 1.2, 0));
        var fence = ContactPatch.Fit(patch, new[] { new SurgeryPart("cloth", PartRole.BallisticCollider, 0, cloth, Affine.Identity),
                new SurgeryPart("cloth skin", PartRole.Visual, 0, cloth, Affine.Identity) },
            new[] { "fence", "fence" }, new[] { "GenericSoft", null }, new string?[] { null, "plaster" }, 0, true);
        Check(fence.Ok && Math.Abs(fence.Definition.RegionPolygon().Bounds().Min.V + 0.91) < 1e-6,
            "a contact patch ends at the lower edge of the object that was hit");
        var beside = new SurgeryPart("container", PartRole.Visual, 1, TriangleMesh(new Vec3(0.05, 0.5, -1), new Vec3(0.05, 1.3, -1), new Vec3(0.05, 0.9, 1)), Affine.Identity);
        var board = ContactPatch.Fit(patch, new[] { target, front, beside }, new[] { "board", "board", "container" },
            new[] { "Wood", null, null }, new[] { null, "wood", "metal" }, 0);
        Check(board.Ok && board.Selected.SequenceEqual(new[] { true, true, false }), "a board contact leaves the object standing beside it whole");
        Check(!ContactPatch.Fit(patch, new[] { target, beside }, new[] { "board", "container" }, new[] { "Wood", null }, new[] { null, "metal" }, 0).Ok,
            "a contact whose only visible surface belongs to a neighbour is rejected");
        // A closed 1 m box: a crate is furniture, the same box in concrete is a building module.
        var box = BoxMesh(new Vec3(0, -0.5, -0.5), new Vec3(1, 0.5, 0.5));
        WallFitResult Box(string material) => ContactPatch.Fit(patch,
            new[] { new SurgeryPart("box", PartRole.BallisticCollider, 0, box, Affine.Identity), new SurgeryPart("box skin", PartRole.Visual, 0, box, Affine.Identity) },
            new[] { "box", "box" }, new[] { material, null }, new string?[] { null, "wood" }, 0);
        Check(Box("Wood").Problem == "furniture, not a building part" && Box("Concrete").Ok, "a crate stays whole, a concrete module of the same size breaks");
        var sheet = Probe("MetalThin", 0);
        Check(sheet.Ok && sheet.Material == WallMaterials.SheetMetal && sheet.Selected.SequenceEqual(new[] { true, true, false }),
            "single skin uses contact material and ignores a distant surface");
        Check(!Probe("Concrete", 0).Ok && !Probe("MetalThick", 0).Ok, "unmeasured fortified surfaces stay protected");
        Check(!Probe("Wood", 2).Ok && !Probe("Wood", -1).Ok, "missing primary collision cannot authorize a contact patch");

        var volume = new CutSpec(Frame, 0, 0.3, 0, hole, true);
        var partial = HoleCutter.Cut(floor, Affine.Identity, volume);
        Check(partial.Changed && partial.Mesh.TriangleCount > 0, "volume: crossing mesh partially clipped");
        var preserved = MeshChecks.Area(partial.Mesh, Affine.Identity, _ => true);
        Check(Math.Abs(preserved - (2 - 0.3 + 0.05 * 0.1 / 2)) < 1e-5, "volume: exact residual area with two depth planes " + preserved);
        var isolated = HoleCutter.Cut(mesh, Affine.Identity, volume);
        Check(!isolated.Changed && SameMesh(isolated.Mesh, mesh), "volume: detached layer beyond depth unaffected");

        var trim = TriangleMesh(new Vec3(0, 1, -1), new Vec3(0.2, 1, -1), new Vec3(0.1, 1, 1));
        var trimCut = HoleCutter.Cut(trim, Affine.Identity, Spec(hole));
        Check(trimCut.Changed && MeshChecks.Area(trimCut.Mesh, Affine.Identity, c => hole.Contains(Frame.Project(c), -1e-6)) < 1e-9,
            "slab: perpendicular geometry inside the slab is cut too");
    }

    private static void RimsCloseTheWall()
    {
        // Front face at d=0 facing -X, back face at d=0.3 facing +X, one mesh.
        var front = GridWall(-2, 2, 0, 3, 6, 4, 0, faceNegativeX: true);
        var back = GridWall(-2, 2, 0, 3, 5, 3, 0.3, faceNegativeX: false);
        var wall = Merge(front, back);
        var hole = ConvexPolygon2.Hull(DamagePolygon.Points(new Point2(0, 1.4), 0.8, 12, 0.15, 777UL))!;
        var spec = Spec(hole);
        var cut = HoleCutter.Cut(wall, Affine.Identity, spec);
        var rimTriangles = RimBuilder.Build(cut, Affine.Identity, spec, new RimRange(0, 0.3), 0, 1.0);
        Check(rimTriangles >= hole.Count * 2, "rims: at least two triangles per hole edge (" + rimTriangles + ")");
        var open = MeshChecks.OpenEdges(cut.Mesh, Affine.Identity, p => Frame.Project(p).U > -1.9 && Frame.Project(p).U < 1.9 && Frame.Project(p).V > 0.1 && Frame.Project(p).V < 2.9);
        Check(open == 0, "rims: closed tube around the hole (" + open + " open edges)");
        var rimStart = cut.Mesh.SubMeshes[0].Count - rimTriangles * 3;
        var inward = true;
        var centre = new Point2(0, 1.4);
        for (var at = rimStart; at < cut.Mesh.SubMeshes[0].Count; at += 3)
        {
            var a = cut.Mesh.Position(cut.Mesh.SubMeshes[0][at]);
            var b = cut.Mesh.Position(cut.Mesh.SubMeshes[0][at + 1]);
            var c = cut.Mesh.Position(cut.Mesh.SubMeshes[0][at + 2]);
            var normal = (b - a).Cross(c - a);
            var mid = Frame.Project((a + b + c) * (1.0 / 3));
            var toCentre = Frame.WorldDirection(centre - mid);
            if (normal.Dot(toCentre) <= 0) inward = false;
        }
        Check(inward, "rims: every rim triangle faces into the hole");
        Check(!MeshChecks.Raycast(cut.Mesh, Affine.Identity, new Vec3(-1, 1.4, 0), new Vec3(1, 0, 0), 3, true, out _), "rims: straight ray through the hole passes");
        Check(MeshChecks.Raycast(cut.Mesh, Affine.Identity, new Vec3(-0.5, 1.4, 0), new Vec3(1, 0, 1.5).Normalized(), 3, true, out _), "rims: oblique ray hits a rim");
        CheckAttributes(cut.Mesh, "rims");
    }

    // A contact patch's hole must not run past the wall into a doorway (its rims would stand there).
    // A nearly level floor (normal 1e-4 off vertical) must not take the horizontal floor axis as U: the exact
    // orthogonality check would abort discovery of the whole map.
    private static void NearlyLevelFloorFrame()
    {
        var normal = new Vec3(1e-4, 1, -5e-5).Normalized();
        var u = new Vec3(1, 0, 0);
        var frame = new WallFrame(new Vec3(1, 2, 3), normal, u, new Vec3(0, 1, 0).Cross(u));
        Check(Math.Abs(frame.Normal.Dot(frame.U)) < 1e-12 && Math.Abs(frame.U.Dot(frame.V)) < 1e-12 && frame.V.Z < -0.999,
            "a nearly level floor gets an orthonormal frame");
    }

    private static void RimsStopAtTheWallEnd()
    {
        var wall = Merge(GridWall(-2, 0.5, 0, 3, 5, 6, 0, faceNegativeX: true), GridWall(-2, 0.5, 0, 3, 5, 6, 0.3, faceNegativeX: false));
        var hole = ConvexPolygon2.Hull(DamagePolygon.Points(new Point2(0.4, 1.4), 0.8, 12, 0.15, 778UL))!;
        var spec = Spec(hole);
        var cut = HoleCutter.Cut(wall, Affine.Identity, spec);
        var rims = RimBuilder.Build(cut, Affine.Identity, spec, new RimRange(0, 0.3), 0, 1.0);
        var triangles = cut.Mesh.SubMeshes[0];
        var outside = 0;
        for (var at = triangles.Count - rims * 3; at < triangles.Count; at += 3)
        {
            var centroid = (cut.Mesh.Position(triangles[at]) + cut.Mesh.Position(triangles[at + 1]) + cut.Mesh.Position(triangles[at + 2])) * (1.0 / 3);
            if (Frame.Project(centroid).U > 0.52) outside++;
        }
        Check(rims > 0 && outside == 0, $"rims: none past the end of the wall ({rims} rim triangles, {outside} in the doorway)");
    }

    private static void SeveralHoles()
    {
        var definition = new WallDefinition
        {
            WallId = "test.holes",
            Origin = new double[] { 0, 0, 0 },
            Normal = new double[] { 1, 0, 0 },
            U = new double[] { 0, 0, 1 },
            V = new double[] { 0, 1, 0 },
            Thickness = 0.3,
            Region = new List<double[]> { new double[] { -2, 0 }, new double[] { 2, 0 }, new double[] { 2, 3 }, new double[] { -2, 3 } },
            Shells = new List<WallShell> { new WallShell { Path = "A", Rims = new List<double[]> { new double[] { 0, 0.3 } } } },
        };
        definition.Validate();
        var wall = Merge(GridWall(-2, 2, 0, 3, 9, 7, 0, faceNegativeX: true), GridWall(-2, 2, 0, 3, 7, 5, 0.3, faceNegativeX: false));
        var part = new SurgeryPart("wall", PartRole.Visual, 0, wall, Affine.Identity);
        var frontArea = MeshChecks.Area(wall, Affine.Identity, c => c.X < 0.15);

        foreach (var (name, holes) in new[]
        {
            ("separate", new[] { ConvexPolygon2.Rectangle(-1.6, -0.9, 0.5, 1.6), ConvexPolygon2.Hull(DamagePolygon.Points(new Point2(0.9, 1.5), 0.6, 12, 0.15, 99UL))! }),
            ("overlapping", new[] { ConvexPolygon2.Rectangle(-1.0, 0.2, 0.4, 1.4), ConvexPolygon2.Hull(DamagePolygon.Points(new Point2(0.3, 1.6), 0.7, 12, 0.15, 5UL))! }),
        })
        {
            for (var index = 0; index < holes.Length; index++) holes[index] = holes[index].Simplified(WallSurgery.MinOutlineEdge);
            var overlap = holes[0].Intersect(holes[1])?.Area ?? 0;
            Check(name == "separate" ? overlap == 0 : overlap > 0.05, name + ": test holes " + (name == "separate" ? "disjoint" : "overlap"));
            var output = WallSurgery.Run(definition, new[] { part }, holes)[0];
            var mesh = output.Cut.Mesh;
            var expected = frontArea - (holes[0].Area + holes[1].Area - overlap);
            Check(Near(MeshChecks.Area(mesh, Affine.Identity, c => c.X < 0.01 && Math.Abs(c.X) < 1e-6), expected, 1e-6), name + ": front face loses exactly the union area");
            foreach (var hole in holes)
            {
                var centre = WallState.Centre(hole);
                Check(!MeshChecks.Raycast(mesh, Affine.Identity, new Vec3(-1, centre.V, centre.U), new Vec3(1, 0, 0), 2, false, out _), name + ": each hole open (double-sided ray)");
            }
            Check(MeshChecks.Raycast(mesh, Affine.Identity, new Vec3(-1, 2.8, -1.8), new Vec3(1, 0, 0), 2, true, out _), name + ": wall away from the holes intact");
            // Rims must not survive inside the union (a rim of one hole running through the other).
            var stray = 0;
            foreach (var subMesh in mesh.SubMeshes)
                for (var at = 0; at < subMesh.Count; at += 3)
                {
                    var c = (mesh.Position(subMesh[at]) + mesh.Position(subMesh[at + 1]) + mesh.Position(subMesh[at + 2])) * (1.0 / 3);
                    if (c.X <= 1e-4 || c.X >= 0.3 - 1e-4) continue; // faces
                    var p = Frame.Project(c);
                    foreach (var hole in holes) if (hole.Contains(p, -1e-3)) stray++;
                }
            Check(stray == 0, name + ": no rim triangles inside the open area (" + stray + ")");
            // Open edges that only bound a micro-slit (< 0.1 mm wide, where a hole corner lies within a few
            // micrometres of a mesh edge) are reported separately; any wider gap fails.
            var (open, micro) = Gaps(mesh, p => Frame.Project(p).U > -1.95 && Frame.Project(p).U < 1.95 && Frame.Project(p).V > 0.05 && Frame.Project(p).V < 2.95);
            Check(open == 0, name + ": closed around every outline (" + open + " open edges, " + micro + " micro-slit edges)");
            CheckWinding(FrontOnly(mesh), new Vec3(-1, 0, 0), name + " front");
        }
    }

    private static (int Open, int Micro) Gaps(MeshData mesh, Func<Vec3, bool> where)
    {
        var counts = new Dictionary<(long, long, long, long, long, long), (int Count, Vec3 P, Vec3 Q)>();
        foreach (var subMesh in mesh.SubMeshes)
            for (var at = 0; at < subMesh.Count; at += 3)
                for (var k = 0; k < 3; k++)
                {
                    var p = mesh.Position(subMesh[at + k]);
                    var q = mesh.Position(subMesh[at + (k + 1) % 3]);
                    if (!where(p) || !where(q)) continue;
                    var key = PositionKey(p, q);
                    counts.TryGetValue(key, out var entry);
                    counts[key] = (entry.Count + 1, p, q);
                }
        var open = new List<(Vec3 P, Vec3 Q)>();
        foreach (var entry in counts.Values) if (entry.Count == 1) open.Add((entry.P, entry.Q));
        int real = 0, micro = 0;
        for (var index = 0; index < open.Count; index++)
        {
            var paired = false;
            for (var other = 0; other < open.Count && !paired; other++)
            {
                if (other == index) continue;
                paired = DistanceToSegment(open[index].P, open[other].P, open[other].Q) < 1e-4 && DistanceToSegment(open[index].Q, open[other].P, open[other].Q) < 1e-4 ||
                         DistanceToSegment(open[other].P, open[index].P, open[index].Q) < 1e-4 && DistanceToSegment(open[other].Q, open[index].P, open[index].Q) < 1e-4;
            }
            if (paired) micro++;
            else real++;
        }
        return (real, micro);
    }

    private static double DistanceToSegment(Vec3 p, Vec3 a, Vec3 b)
    {
        var ab = b - a;
        var t = Math.Max(0, Math.Min(1, (p - a).Dot(ab) / Math.Max(ab.Dot(ab), 1e-30)));
        return (p - (a + ab * t)).Length;
    }

    private static MeshData FrontOnly(MeshData mesh)
    {
        var copy = mesh.Clone();
        var triangles = copy.SubMeshes[0];
        var kept = new List<int>();
        for (var at = 0; at < triangles.Count; at += 3)
        {
            var c = (copy.Position(triangles[at]) + copy.Position(triangles[at + 1]) + copy.Position(triangles[at + 2])) * (1.0 / 3);
            if (Math.Abs(c.X) > 1e-6) continue;
            kept.AddRange(new[] { triangles[at], triangles[at + 1], triangles[at + 2] });
        }
        triangles.Clear();
        triangles.AddRange(kept);
        return copy;
    }

    private static void TransformedMesh()
    {
        var rotation = new Affine(new double[] { 1, 0, 0, 5, 0, 0, 1, 0.03, 0, -1, 0, -2 }); // local z -> world y, local y -> world -z
        var inverse = rotation.Inverse();
        var world = GridWall(-2, 2, 0, 3, 6, 4, 5, faceNegativeX: true);
        var local = Transform(world, inverse);
        var frame = new WallFrame(new Vec3(5, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 0, 1), new Vec3(0, 1, 0));
        var hole = ConvexPolygon2.Rectangle(-1.2, -0.4, 0.6, 2.2);
        var spec = new CutSpec(frame, 0, 0.3, 0.02, hole);
        var cut = HoleCutter.Cut(local, rotation, spec);
        var expected = MeshChecks.Area(local, rotation) - hole.Area;
        Check(Near(MeshChecks.Area(cut.Mesh, rotation), expected, 1e-5), "transform: area conserved in world space");
        Check(!MeshChecks.Raycast(cut.Mesh, rotation, new Vec3(4, 1.4, -0.8), new Vec3(1, 0, 0), 2, true, out _), "transform: hole open in world space");
        Check(MeshChecks.Raycast(cut.Mesh, rotation, new Vec3(4, 2.5, -0.8), new Vec3(1, 0, 0), 2, true, out _), "transform: wall above the hole intact");
        Check(Near(rotation.Inverse().Point(rotation.Point(new Vec3(1, 2, 3))).Y, 2, 1e-12), "transform: inverse");
    }

    private static void State()
    {
        var definition = new WallDefinition
        {
            WallId = "test.wall",
            Origin = new double[] { 0, 0, 0 },
            Normal = new double[] { 1, 0, 0 },
            U = new double[] { 0, 0, 1 },
            V = new double[] { 0, 1, 0 },
            Thickness = 0.3,
            Region = new List<double[]> { new double[] { -3, 0.03 }, new double[] { 3, 0.03 }, new double[] { 3, 2.8 }, new double[] { -3, 2.8 } },
            Shells = new List<WallShell> { new WallShell { Path = "A/B" } },
        };
        definition.Validate();
        var state = new WallState(definition);
        Check(!state.Apply(new WallImpact(new Point2(0, 1), 3.0, 1, ImpactSource.Damage)), "state: explosion beyond the distance limit ignored");
        Check(state.Apply(new WallImpact(new Point2(0, 0.1), 0.5, 2, ImpactSource.Damage)), "state: near explosion opens a hole");
        var lowest = double.MaxValue;
        foreach (var hole in state.Holes) lowest = Math.Min(lowest, hole.Bounds().Min.V);
        Check(Near(lowest, 0.03, 1e-9), "state: a low explosion breaks down to the floor (walkable)");
        var firstArea = state.OpenArea;
        Check(firstArea > 1.0, $"state: hole size from the damage radius ({firstArea:0.00} m2)");
        Check(!state.Apply(new WallImpact(new Point2(0, 0.1), 0.5, 2, ImpactSource.Damage)), "state: same impact again changes nothing");
        Check(state.Apply(new WallImpact(new Point2(0.6, 1.0), 0.2, 3, ImpactSource.Damage)) && state.LastOutcome == ImpactOutcome.Grew && state.OpenArea > firstArea,
            "state: overlapping impact grows the opening");
        Check(state.Apply(new WallImpact(new Point2(-2.4, 1.4), 0.3, 4, ImpactSource.Damage)) && state.LastOutcome == ImpactOutcome.Opened, "state: distant impact opens a second hole");
        var replay = new WallState(definition);
        foreach (var impact in state.Impacts) replay.Apply(impact);
        var same = replay.Holes.Count == state.Holes.Count && replay.Revision == state.Revision;
        for (var hole = 0; same && hole < state.Holes.Count; hole++)
        {
            same = replay.Holes[hole].Count == state.Holes[hole].Count;
            for (var index = 0; same && index < state.Holes[hole].Count; index++)
                same = replay.Holes[hole][index].U == state.Holes[hole][index].U && replay.Holes[hole][index].V == state.Holes[hole][index].V;
        }
        Check(same, "state: replaying the impacts reproduces the holes exactly");
        var region = definition.RegionPolygon();
        var inside = true;
        foreach (var hole in state.Holes) foreach (var point in hole.Points) inside &= region.Contains(point, 1e-9);
        Check(inside, "state: holes stay inside the region");
        for (var sequence = 10; sequence < 40; sequence++)
            state.Apply(new WallImpact(new Point2(-2.8 + (sequence % 12) * 0.5, 0.5 + (sequence % 5) * 0.45), 0.4, sequence, ImpactSource.Damage));
        Check(state.Holes.Count <= WallState.MaxHoles, "state: hole count capped (" + state.Holes.Count + ")");
        state.Reset();
        Check(!state.HasHoles && state.Impacts.Count == 0, "state: reset clears holes and impacts");
        var a = DamagePolygon.Points(new Point2(0, 0), 1, 14, 0.18, DamagePolygon.Seed("w", 5));
        var b = DamagePolygon.Points(new Point2(0, 0), 1, 14, 0.18, DamagePolygon.Seed("w", 5));
        var c = DamagePolygon.Points(new Point2(0, 0), 1, 14, 0.18, DamagePolygon.Seed("w", 6));
        Check(a[3].U == b[3].U && a[3].V == b[3].V && a[3].U != c[3].U, "damage: seeded, deterministic, sequence-dependent");
        var radii = true;
        foreach (var p in a) radii &= p.Length >= 0.82 - 1e-9 && p.Length <= 1.18 + 1e-9;
        Check(radii, "damage: radius within the jitter envelope");
        Check(PartRoles.FromName("Area_03_inside_wall_A_decal_LOD0") == PartRole.Decal && PartRoles.FromName("Factory_boiler_room_BALLISTIC_concrete") == PartRole.BallisticCollider &&
              PartRoles.FromName("Area_03_inside_wall_A_COLLIDER") == PartRole.MovementCollider && PartRoles.FromName("Area_03_inside_wall_A_SHADOW_LOD0") == PartRole.Shadow &&
              PartRoles.FromName("Area_03_inside_wall_A_LOD0") == PartRole.Visual, "roles: EFT part names");
    }

    private static CutSpec Spec(ConvexPolygon2 hole) => new CutSpec(Frame, 0, 0.3, 0.02, hole);

    private static MeshData GridWall(double u0, double u1, double v0, double v1, int columns, int rows, double depth, bool faceNegativeX)
    {
        var mesh = Empty();
        var values = new VertexValues();
        var normal = new Vec3(faceNegativeX ? -1 : 1, 0, 0);
        for (var row = 0; row <= rows; row++)
            for (var column = 0; column <= columns; column++)
            {
                var z = u0 + (u1 - u0) * column / columns;
                var y = v0 + (v1 - v0) * row / rows;
                Fill(values, new Vec3(depth, y, z), normal);
                mesh.Append(values);
            }
        var triangles = mesh.SubMeshes[0];
        for (var row = 0; row < rows; row++)
            for (var column = 0; column < columns; column++)
            {
                var i = row * (columns + 1) + column;
                var right = i + 1;
                var up = i + columns + 1;
                var diagonal = up + 1;
                // cross(b-a, c-a) is the front normal: (i, up, right) gives +X, (i, right, up) gives -X.
                if (faceNegativeX) Add(triangles, i, right, up, up, right, diagonal);
                else Add(triangles, i, up, right, up, diagonal, right);
            }
        return mesh;
    }

    public static MeshData BoxMesh(Vec3 min, Vec3 max)
    {
        var mesh = Empty();
        var values = new VertexValues();
        Vec3 Corner(int i) => new((i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z);
        int[] quads = { 0, 2, 3, 1, 4, 5, 7, 6, 0, 1, 5, 4, 2, 6, 7, 3, 0, 4, 6, 2, 1, 3, 7, 5 };
        for (var q = 0; q < quads.Length; q += 4)
            foreach (var (a, b, c) in new[] { (q, q + 1, q + 2), (q, q + 2, q + 3) })
            {
                var p = new[] { Corner(quads[a]), Corner(quads[b]), Corner(quads[c]) };
                var normal = (p[1] - p[0]).Cross(p[2] - p[0]).Normalized();
                foreach (var point in p)
                {
                    mesh.SubMeshes[0].Add(mesh.VertexCount);
                    Fill(values, point, normal);
                    mesh.Append(values);
                }
            }
        return mesh;
    }

    private static MeshData TriangleMesh(Vec3 a, Vec3 b, Vec3 c)
    {
        var mesh = Empty();
        var values = new VertexValues();
        var normal = (b - a).Cross(c - a).Normalized();
        foreach (var p in new[] { a, b, c })
        {
            Fill(values, p, normal);
            mesh.Append(values);
        }
        mesh.SubMeshes[0].AddRange(new[] { 0, 1, 2 });
        return mesh;
    }

    private static void Fill(VertexValues values, Vec3 p, Vec3 normal)
    {
        values.Clear();
        values.SetPosition(p);
        values.SetVector(VertexSlot.Normal, normal, 0);
        values.SetVector(VertexSlot.Tangent, new Vec3(0, 0, 1), 1);
        var color = values.Slot(VertexSlot.Color);
        color[0] = (float)Frac(p.Z * 0.1 + 0.5);
        color[1] = (float)Frac(p.Y * 0.2);
        color[2] = 0.25f;
        color[3] = 1f;
        var uv = values.Slot(VertexSlot.TexCoord0);
        uv[0] = (float)(p.Z * 0.5);
        uv[1] = (float)(p.Y * 0.5 + p.X);
    }

    private static double Frac(double x) => Math.Max(0, Math.Min(1, x));

    private static MeshData Empty() => new MeshData("test", GameLayout, 0, new[] { Array.Empty<byte>() }, new List<List<int>> { new List<int>() });

    internal static MeshData FromTriangles(IReadOnlyList<Vec3> points, string name = "test")
    {
        var mesh = new MeshData(name, GameLayout, 0, new[] { Array.Empty<byte>() }, new List<List<int>> { new List<int>() });
        var values = new VertexValues();
        for (var t = 0; t + 2 < points.Count; t += 3)
        {
            var normal = (points[t + 1] - points[t]).Cross(points[t + 2] - points[t]).Normalized();
            for (var k = 0; k < 3; k++)
            {
                Fill(values, points[t + k], normal);
                mesh.SubMeshes[0].Add(mesh.Append(values));
            }
        }
        return mesh;
    }

    private static void Add(List<int> list, params int[] indices) => list.AddRange(indices);

    private static MeshData Merge(MeshData a, MeshData b)
    {
        var merged = a.Clone();
        var values = new VertexValues();
        var offset = merged.VertexCount;
        for (var vertex = 0; vertex < b.VertexCount; vertex++)
        {
            b.Read(vertex, values);
            values.SetPosition(b.Position(vertex));
            merged.Append(values);
        }
        foreach (var index in b.SubMeshes[0]) merged.SubMeshes[0].Add(index + offset);
        return merged;
    }

    private static MeshData Transform(MeshData mesh, Affine transform)
    {
        var result = Empty();
        var values = new VertexValues();
        for (var vertex = 0; vertex < mesh.VertexCount; vertex++)
        {
            mesh.Read(vertex, values);
            values.SetPosition(transform.Point(mesh.Position(vertex)));
            result.Append(values);
        }
        result.SubMeshes[0].AddRange(mesh.SubMeshes[0]);
        return result;
    }

    private static void CheckCrackFree(MeshData mesh, ConvexPolygon2 hole, double u0, double u1, double v0, double v1, string name)
    {
        var bad = 0;
        var openTotal = 0;
        var byPosition = new Dictionary<(long, long, long, long, long, long), int>();
        foreach (var subMesh in mesh.SubMeshes)
            for (var at = 0; at < subMesh.Count; at += 3)
                for (var k = 0; k < 3; k++)
                {
                    var p = mesh.Position(subMesh[at + k]);
                    var q = mesh.Position(subMesh[at + (k + 1) % 3]);
                    var key = PositionKey(p, q);
                    byPosition.TryGetValue(key, out var count);
                    byPosition[key] = count + 1;
                }
        foreach (var entry in byPosition)
        {
            if (entry.Value != 1) continue;
            openTotal++;
            var p = new Vec3(entry.Key.Item1 / 1e6, entry.Key.Item2 / 1e6, entry.Key.Item3 / 1e6);
            var q = new Vec3(entry.Key.Item4 / 1e6, entry.Key.Item5 / 1e6, entry.Key.Item6 / 1e6);
            var mid = Frame.Project((p + q) * 0.5);
            var onBorder = Near(mid.U, u0, 1e-5) || Near(mid.U, u1, 1e-5) || Near(mid.V, v0, 1e-5) || Near(mid.V, v1, 1e-5);
            var onHole = false;
            for (var edge = 0; edge < hole.Count; edge++)
                if (Math.Abs(hole.Signed(edge, mid)) < 1e-5 && hole.Contains(mid, 1e-5)) onHole = true;
            if (!onBorder && !onHole) bad++;
        }
        Check(bad == 0, name + ": crack-free (" + bad + " interior open edges of " + openTotal + ")");
    }

    private static (long, long, long, long, long, long) PositionKey(Vec3 p, Vec3 q)
    {
        var a = (R(p.X), R(p.Y), R(p.Z));
        var b = (R(q.X), R(q.Y), R(q.Z));
        if (a.CompareTo(b) > 0) (a, b) = (b, a);
        return (a.Item1, a.Item2, a.Item3, b.Item1, b.Item2, b.Item3);
    }

    private static long R(double value) => (long)Math.Round(value * 1e6);

    private static void CheckWinding(MeshData mesh, Vec3 expected, string name)
    {
        var wrong = 0;
        foreach (var subMesh in mesh.SubMeshes)
            for (var at = 0; at < subMesh.Count; at += 3)
            {
                var a = mesh.Position(subMesh[at]);
                var normal = (mesh.Position(subMesh[at + 1]) - a).Cross(mesh.Position(subMesh[at + 2]) - a);
                // Micro-slivers (< 1e-9 m2) may round either way; they exist only to keep the mesh closed.
                if (normal.Dot(expected) <= 0 && normal.Length / 2 > 1e-9) wrong++;
            }
        Check(wrong == 0, name + ": winding preserved (" + wrong + " flipped)");
    }

    private static void CheckAttributes(MeshData mesh, string name)
    {
        var values = new VertexValues();
        var uvError = 0.0;
        var colorError = 0.0;
        var normalError = 0.0;
        var used = new HashSet<int>();
        foreach (var subMesh in mesh.SubMeshes) foreach (var index in subMesh) used.Add(index);
        foreach (var vertex in used)
        {
            mesh.Read(vertex, values);
            var p = mesh.Position(vertex);
            var normal = values.Slot(VertexSlot.Normal);
            normalError = Math.Max(normalError, Math.Abs(Math.Sqrt(normal[0] * normal[0] + normal[1] * normal[1] + normal[2] * normal[2]) - 1));
            if (Math.Abs(normal[0]) < 0.9) continue; // rim vertex: planar UVs, checked elsewhere
            var uv = values.Slot(VertexSlot.TexCoord0);
            uvError = Math.Max(uvError, Math.Max(Math.Abs(uv[0] - p.Z * 0.5), Math.Abs(uv[1] - (p.Y * 0.5 + p.X))));
            var color = values.Slot(VertexSlot.Color);
            colorError = Math.Max(colorError, Math.Abs(color[0] - Frac(p.Z * 0.1 + 0.5)));
        }
        Check(uvError < 1e-5, name + ": UVs interpolated exactly (max error " + uvError + ")");
        Check(colorError <= 1.0 / 255 + 1e-6, name + ": vertex colours interpolated within 8-bit precision (" + colorError + ")");
        Check(normalError < 2e-3, name + ": normals unit length after interpolation (" + normalError + ")");
    }

    private static void CheckUntouched(MeshData source, CutResult cut, ConvexPolygon2 hole, string name)
    {
        var (min, max) = hole.Bounds();
        var sourceTriangles = new HashSet<(int, int, int)>();
        var expected = 0;
        for (var at = 0; at < source.SubMeshes[0].Count; at += 3)
        {
            var t = (source.SubMeshes[0][at], source.SubMeshes[0][at + 1], source.SubMeshes[0][at + 2]);
            double minU = double.MaxValue, maxU = double.MinValue, minV = double.MaxValue, maxV = double.MinValue;
            foreach (var index in new[] { t.Item1, t.Item2, t.Item3 })
            {
                var p = Frame.Project(source.Position(index));
                minU = Math.Min(minU, p.U);
                maxU = Math.Max(maxU, p.U);
                minV = Math.Min(minV, p.V);
                maxV = Math.Max(maxV, p.V);
            }
            if (maxU <= min.U || minU >= max.U || maxV <= min.V || minV >= max.V) { sourceTriangles.Add(t); expected++; }
        }
        var found = 0;
        for (var at = 0; at < cut.Mesh.SubMeshes[0].Count; at += 3)
            if (sourceTriangles.Contains((cut.Mesh.SubMeshes[0][at], cut.Mesh.SubMeshes[0][at + 1], cut.Mesh.SubMeshes[0][at + 2]))) found++;
        // Neighbours split at an extended hole line (T-junction repair) are the only exception.
        Check(found >= expected - cut.Stats.Repaired && found > 0, name + ": triangles away from the hole kept as-is (" + found + "/" + expected + ", repaired " + cut.Stats.Repaired + ")");
        var identical = true;
        for (var vertex = 0; vertex < source.VertexCount && identical; vertex++) identical = cut.Mesh.VertexBytesEqual(vertex, source, vertex);
        Check(identical, name + ": original vertices byte-identical");
    }

    private static bool SameMesh(MeshData a, MeshData b)
    {
        if (a.VertexCount != b.VertexCount || a.SubMeshes.Count != b.SubMeshes.Count) return false;
        for (var vertex = 0; vertex < a.VertexCount; vertex++)
            if (!a.VertexBytesEqual(vertex, b, vertex)) return false;
        for (var subMesh = 0; subMesh < a.SubMeshes.Count; subMesh++)
            if (!a.SubMeshes[subMesh].SequenceEqual(b.SubMeshes[subMesh])) return false;
        return true;
    }
}
