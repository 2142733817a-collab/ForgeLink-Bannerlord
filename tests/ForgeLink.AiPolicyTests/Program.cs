using ForgeLink.Editor;
using Newtonsoft.Json.Linq;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static AiBounds Bounds(double minX, double minY, double minZ, double maxX, double maxY, double maxZ) => new(minX, minY, minZ, maxX, maxY, maxZ);

var policy = new AiEditPolicy();
var box = Bounds(0, 0, 0, 100, 100, 20);
var inside = Bounds(5, 5, 0, 8, 8, 4);
var outside = Bounds(98, 5, 0, 102, 8, 4);
policy.SetBox("scene_a", box);
Check(!policy.Resume("scene_b"), "Another scene must not enable editing.");
Check(policy.Resume("scene_a"), "The bound scene should enable editing.");
var ticket = policy.Ticket();
Check(!policy.TryBeginObject(ticket, "scene_a", outside, null, out _), "An object crossing the box must be rejected.");
Check(!policy.TryBeginObject(ticket, "scene_a", inside, outside, out _), "An object already crossing the boundary cannot be moved.");
Check(!policy.TryBeginObject(ticket, "scene_b", inside, null, out _), "Scene changes must reject old requests.");
Check(policy.TryBeginObject(ticket, "scene_a", inside, null, out var running), "A bounded object should be allowed.");
policy.Pause();
Check(!policy.IsSettled, "Pause must wait for an in-flight operation.");
Check(!policy.TryBeginObject(ticket, "scene_a", inside, null, out _), "Pause must reject queued operations immediately.");
running.Dispose(); running.Dispose();
Check(policy.IsSettled, "The pause must settle when the operation finishes.");
Check(policy.Resume("scene_a"), "A paused task should resume.");
Check(!policy.TryBeginObject(ticket, "scene_a", inside, null, out _), "Resume must invalidate stale queued work.");
ticket = policy.Ticket();
Check(!policy.TryBeginBrush(ticket, "scene_a", 2, 2, 2, 0.5, Bounds(0, 0, 0, 4, 4, 2), out _), "Brush margin crossing the box must be rejected.");
Check(!policy.TryBeginBrush(ticket, "scene_a", 20, 20, 2, 0, Bounds(18, 18, -1, 22, 22, 2), out _), "Brush height changes outside the box must be rejected.");
Check(policy.TryBeginBrush(ticket, "scene_a", 20, 20, 2, 0.5, Bounds(17, 17, 0, 23, 23, 2), out var brush), "A fully bounded brush should be allowed.");
brush.Dispose();
policy.SetBox("scene_a", Bounds(0, 0, 0, 10, 10, 10));
Check(!policy.TryBeginObject(ticket, "scene_a", inside, null, out _), "A changed box must invalidate old requests.");
policy.SetWholeTerrain("scene_a", Bounds(0, 0, -100, 200, 150, 100));
Check(policy.IsWholeTerrain && policy.Paused && policy.Resume("scene_a"), "Whole-terrain scope must be identifiable and start paused.");
policy.SetBox("scene_a", box);
Check(!policy.IsWholeTerrain, "An explicit Box must replace whole-terrain scope.");
var regions = new AiRegionCoordinator();
var firstRegion = new AiEditPolicy(regions, "chat-a"); var secondRegion = new AiEditPolicy(regions, "chat-b");
firstRegion.SetBox("scene_a", Bounds(0, 0, 0, 20, 20, 5));
bool overlapRejected = false;
try { secondRegion.SetBox("scene_a", Bounds(19, 0, 100, 30, 20, 110)); } catch (InvalidOperationException) { overlapRejected = true; }
Check(overlapRejected && !secondRegion.HasBox, "Chat areas must reject XY overlap even when their vertical ranges differ.");
secondRegion.SetBox("scene_a", Bounds(20, 0, 0, 30, 20, 5));
Check(secondRegion.HasBox, "Boxes touching at an edge must be allowed.");
bool resizeRejected = false;
try { firstRegion.SetBox("scene_a", Bounds(0, 0, 0, 21, 20, 5)); } catch (InvalidOperationException) { resizeRejected = true; }
Check(resizeRejected && firstRegion.TryGetBox("scene_a", out var preserved) && preserved.MaxX == 20,
    "A conflicting resize must preserve the previous reservation.");
secondRegion.Clear(); firstRegion.SetBox("scene_a", Bounds(0, 0, 0, 21, 20, 5));
Check(firstRegion.TryGetBox("scene_a", out var expanded) && expanded.MaxX == 21, "Clearing a chat must release its reservation.");
secondRegion.SetBox("scene_b", Bounds(0, 0, 0, 10, 10, 5));
Check(secondRegion.HasBox, "Claims in different scene instances must not conflict.");
double c = Math.Sqrt(0.5);
var rotated = AiBounds.FromFrame(50, 50, 10, 20 * c, 20 * c, 0, -20 * c, 20 * c, 0, 0, 0, 12);
var cameraPlan = AiBoxCameraPlan.Create(rotated, new JObject());
var overviewPlans = AiBoxCameraPlan.Overview(rotated);
Check(overviewPlans.Length == 4 && overviewPlans.All(view => rotated.ContainsPoint(view.X, view.Y, view.Z) &&
    rotated.ContainsPoint(view.TargetX, view.TargetY, view.TargetZ)) && overviewPlans.Select(view => (view.X, view.Y, view.Z)).Distinct().Count() == 4,
    "One Box observation must plan four distinct in-range views, including for rotated boxes.");
for (int i = 0; i < overviewPlans.Length; i++)
{
    double expectedS = i < 2 ? .42 : -.42, expectedF = i % 2 == 0 ? .42 : -.42;
    Check(Math.Abs(overviewPlans[i].X - (rotated.CenterX + expectedS * rotated.SX + expectedF * rotated.FX + .42 * rotated.UX)) < .00001 &&
        Math.Abs(overviewPlans[i].Y - (rotated.CenterY + expectedS * rotated.SY + expectedF * rotated.FY + .42 * rotated.UY)) < .00001,
        "Each overview camera must be near a different upper corner of the rotated Box.");
}
Check(AiBoxCameraPlan.Overview(rotated, new JObject { ["fov"] = 80 }).All(view => view.FovDegrees == 80),
    "The requested overview field of view must be applied to each direction.");
var hillBox = Bounds(0, 0, 0, 20, 20, 20);
var hillViews = AiBoxCameraPlan.Overview(hillBox, null, (x, y) => Math.Abs(x - 10) > 7 || Math.Abs(y - 10) > 7 ? 19 : 10);
Check(hillViews.All(view => view.Z > 10 && Math.Abs(view.X - 10) <= 7 && Math.Abs(view.Y - 10) <= 7 && view.TargetZ == 11),
    "An underground corner camera must move inward and aim toward the sampled ground.");
Check(rotated.ContainsPoint(cameraPlan.X, cameraPlan.Y, cameraPlan.Z) && rotated.ContainsPoint(cameraPlan.TargetX, cameraPlan.TargetY, cameraPlan.TargetZ),
    "Automatic observation camera and target must stay in the actual rotated Box.");
var closeup = AiBoxCameraPlan.Create(rotated, new JObject { ["camera"] = new JArray(50, 50, 12), ["target"] = new JArray(50, 50, 8), ["fov"] = 50 });
Check(closeup.Z == 12 && closeup.TargetZ == 8 && closeup.FovDegrees == 50, "An agent must be able to choose its own close-up within the Box.");
bool cameraOutsideRejected = false;
try { AiBoxCameraPlan.Create(rotated, new JObject { ["camera"] = new JArray(62, 62, 10), ["target"] = new JArray(50, 50, 10) }); } catch (ArgumentException) { cameraOutsideRejected = true; }
Check(cameraOutsideRejected, "A camera in the enclosing AABB but outside the rotated Box must be rejected.");
bool samePointRejected = false;
try { AiBoxCameraPlan.Create(rotated, new JObject { ["camera"] = new JArray(50, 50, 10), ["target"] = new JArray(50, 50, 10) }); } catch (ArgumentException) { samePointRejected = true; }
Check(samePointRejected, "A degenerate viewing direction must be rejected.");
Check(rotated.ContainsPoint(50, 50, 10) && !rotated.ContainsPoint(62, 62, 10) &&
    62 < rotated.MaxX && 62 < rotated.MaxY,
    "A rotated Box must include its center but exclude a point inside only its world-axis envelope.");
Check(rotated.Contains(Bounds(49, 49, 9, 51, 51, 11)) && !rotated.Contains(Bounds(61, 61, 9, 62, 62, 11)),
    "Whole object bounds must fit inside the actual rotated volume.");
var rotatedPolicy = new AiEditPolicy(); rotatedPolicy.SetBox("rotated", rotated); Check(rotatedPolicy.Resume("rotated"), "A rotated box must enable editing.");
var rotatedTicket = rotatedPolicy.Ticket();
Check(rotatedPolicy.TryBeginObject(rotatedTicket, "rotated", Bounds(49, 49, 9, 51, 51, 11), null, out var safeObject),
    "A contained object in a rotated Box must be editable."); safeObject.Dispose();
Check(!rotatedPolicy.TryBeginObject(rotatedTicket, "rotated", Bounds(61, 61, 9, 62, 62, 11), null, out _),
    "An object inside the envelope but outside the rotated Box must be rejected.");
Check(rotatedPolicy.TryBeginBrush(rotatedTicket, "rotated", 50, 50, 2, 1, Bounds(48, 48, 9, 52, 52, 11), out var safeBrush),
    "A brush and its margin fully inside a rotated Box must be editable."); safeBrush.Dispose();
Check(!rotatedPolicy.TryBeginBrush(rotatedTicket, "rotated", 56, 56, 1, 1, Bounds(55, 55, 9, 57, 57, 11), out _),
    "A brush whose sampling margin crosses a rotated edge must be rejected before editing.");
var tilted = AiBounds.FromFrame(0, 0, 0, 10, 0, 0, 0, 10 * Math.Sqrt(0.75), 5, 0, -5, 10 * Math.Sqrt(0.75));
Check(tilted.ContainsPoint(0, 0, 0) && !tilted.ContainsPoint(0, 6, 6),
    "An arbitrarily tilted Box must enforce its actual three-dimensional faces.");
var diamond = AiBounds.FromFrame(0, 0, 0, 20 * c, 20 * c, 0, -20 * c, 20 * c, 0, 0, 0, 10);
var diagonalGap = Bounds(12, 12, 100, 14, 14, 110);
Check(!diamond.OverlapsGround(diagonalGap) && diamond.OverlapsGround(Bounds(-1, -1, 100, 1, 1, 110)),
    "Concurrent chats must compare actual rotated ground footprints, including across different heights.");
var rotatedRegions = new AiRegionCoordinator();
var rotatedFirst = new AiEditPolicy(rotatedRegions, "first"); var rotatedSecond = new AiEditPolicy(rotatedRegions, "second");
rotatedFirst.SetBox("scene", diamond); rotatedSecond.SetBox("scene", diagonalGap);
bool rotatedOverlapRejected = false;
try { rotatedSecond.SetBox("scene", Bounds(-1, -1, 100, 1, 1, 110)); } catch (InvalidOperationException) { rotatedOverlapRejected = true; }
Check(rotatedOverlapRejected, "Overlapping rotated ground footprints must remain exclusive to one chat.");
bool singularRejected = false;
try { _ = AiBounds.FromFrame(0, 0, 0, 1, 0, 0, 2, 0, 0, 0, 0, 1); } catch (ArgumentException) { singularRejected = true; }
Check(singularRejected, "A singular Box transform must not authorize editing.");
bool invalid = false;
try { _ = new AiBounds(double.NaN, 0, 0, 1, 1, 1); } catch (ArgumentException) { invalid = true; }
Check(invalid, "Non-finite coordinates must be rejected.");
Check(!AiAutosavePolicy.ShouldRun(false, false, false), "Offline and AI-only editors never start automatic saves.");
Check(!AiAutosavePolicy.ShouldRun(true, true, false), "An empty host or a pending download must not start the save clock.");
Check(AiAutosavePolicy.ShouldRun(true, true, true), "A host with a confirmed collaborator starts automatic backup.");
Check(!AiAutosavePolicy.ShouldRun(true, false, true), "A guest never saves as host.");
Check(!AiAutosavePolicy.ShouldRun(false, true, true), "A pending connection cannot start the timer.");

string tempRoot = Path.Combine(Path.GetTempPath(), "ForgeLinkAiTests_" + Guid.NewGuid().ToString("N"));
try
{
    var chatBoxStore = new AiBoxStore(Path.Combine(tempRoot, "chat-one"));
    var otherChatStore = new AiBoxStore(Path.Combine(tempRoot, "chat-two"));
    chatBoxStore.Save("module-a|map", rotated);
    chatBoxStore.Save("module-b|map", tilted);
    otherChatStore.Save("module-a|map", diamond);
    var reopenedStore = new AiBoxStore(Path.Combine(tempRoot, "chat-one"));
    Check(reopenedStore.Load("module-a|map") is AiBounds savedRotated && savedRotated.SameShape(rotated, 0.000001) &&
        reopenedStore.Load("module-b|map") is AiBounds savedTilted && savedTilted.SameShape(tilted, 0.000001) &&
        otherChatStore.Load("module-a|map") is AiBounds otherSaved && otherSaved.SameShape(diamond, 0.000001),
        "Box position, rotation and scale must persist independently per map, module and chat.");
    chatBoxStore.Save("module-a|map", tilted);
    Check(reopenedStore.Load("module-a|map") is AiBounds updated && updated.SameShape(tilted, 0.000001),
        "Updating a saved Box must atomically replace its previous transform.");
    chatBoxStore.Delete("module-a|map");
    Check(!reopenedStore.Load("module-a|map").HasValue && reopenedStore.Load("module-b|map").HasValue && otherChatStore.Load("module-a|map").HasValue,
        "Clearing one chat's Box on one map must not remove any other saved Box.");
    string chatsRoot = Path.Combine(tempRoot, "chats");
    var autoStore = new AiBoxStore(Path.Combine(chatsRoot, Guid.NewGuid().ToString("N")));
    autoStore.Save("module-auto|map", rotated);
    Check(AiBoxStore.AnyForScene(chatsRoot, "module-auto|map") && !AiBoxStore.AnyForScene(chatsRoot, "module-auto|other"),
        "Map opening must detect saved chat Boxes without connecting or opening the AI panel.");
    autoStore.Delete("module-auto|map");
    Check(!AiBoxStore.AnyForScene(chatsRoot, "module-auto|map"), "Clearing the last saved Box must disable automatic loading for that map.");
    var journal = new AiTaskJournal(tempRoot, "scene_a", "Build a fence; api_key=secretvalue", "1.5.7");
    string id = journal.Begin("create", "prefab=fence; x=4");
    journal.Complete(id, "create", "applied", "editor reported success");
    bool repeated = false;
    try { journal.Complete(id, "create", "applied", "duplicate"); } catch (InvalidOperationException) { repeated = true; }
    Check(repeated, "Duplicate acknowledgements must not count twice.");
    string unresolved = journal.Begin("move", "x=6");
    journal.Finish("interrupted", "save and reopen not verified", "AI suggestion: place the fence; token=secretvalue");
    var events = File.ReadAllLines(journal.EventsPath).Select(JObject.Parse).ToArray();
    Check(events.Length == 5 && (string)events[1]["status"] == "requested" && (string)events[2]["status"] == "applied", "The journal must retain ordered request and result events.");
    Check(!File.ReadAllText(journal.EventsPath).Contains("secretvalue"), "Credentials must not be written to the event log.");
    string summary = File.ReadAllText(journal.SummaryPath);
    Check(summary.Contains("仍待确认：1") && summary.Contains("save and reopen not verified"), "The summary must preserve unconfirmed work and verification limits.");
    Check(summary.Contains("未经独立验证") && summary.Contains("AI suggestion") && !summary.Contains("secretvalue"), "AI conclusions must be labeled and redacted separately from recorded operations.");
    var history = AiTaskJournal.RecentSummaries(tempRoot);
    Check(history.Length == 1 && history[0].Contains("save and reopen not verified"), "Later tasks must be able to read bounded summaries with their verification limits.");
    Check((string)events[3]["requestId"] == unresolved, "The unfinished operation must remain identifiable.");
}
finally
{
    string full = Path.GetFullPath(tempRoot);
    string intendedParent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
    if (Directory.Exists(full) && string.Equals(Path.GetDirectoryName(full), intendedParent, StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(full).StartsWith("ForgeLinkAiTests_", StringComparison.Ordinal)) Directory.Delete(full, true);
}
Console.WriteLine("PASS: scene-bound box, complete object bounds, brush footprint, pause, stale work, and ordered task journal");
