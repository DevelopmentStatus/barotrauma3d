using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// <see cref="RenderSettings.HeadFollowsLook"/>: a 3D player's head turns to where their camera looks, so the
/// helmet lamp on it (a diving suit's) shines there.
/// <list type="bullet">
/// <item>Up and down goes through the game's own physics. Vanilla's <c>AnimController.RotateHead</c> turns the head
/// limb towards the 2D cursor, clamped to the neck joint's limits, but humans only use it while aiming: otherwise
/// <c>HeadAngle</c> holds the head at a fixed angle. For a character noted here (<see cref="Note"/>), the standing
/// and swimming animations see no fixed angle, and <c>RotateHead</c> aims at the noted pitch instead of the cursor.
/// The 3D cursor is the look projected onto the ship's plane, which exaggerates the pitch when looking across the
/// hull, so the cursor is swapped for one along the true pitch just for that call and put back right after; aiming,
/// firing and the network keep the real one. The neck limits still apply.</item>
/// <item>Side to side is visual only: the renderer turns the head bone and its lamp about the vertical, within the
/// first-person look clamp (see <c>EntitySprites</c> and <see cref="CharacterModels"/>).</item>
/// </list>
/// The local player is noted from their own camera, other 3D players from the server relay (<see cref="RemoteViews"/>).
/// Everyone else, and anyone not drawn in the last quarter second, keeps vanilla's head.
/// </summary>
internal static class HeadLook
{
    private const long StaleMilliseconds = 250;

    private sealed class Entry
    {
        /// <summary>Look elevation above the horizontal (radians).</summary>
        internal float Pitch;
        /// <summary>The in-plane turn the renderer gives the drawn ragdoll (swim tilt, radians), undone here.</summary>
        internal float Tilt;
        /// <summary>The direction RotateHead was last given (simulation plane, radians), for <see cref="Describe"/>.</summary>
        internal float Target;
        internal long At;
    }

    private static readonly ConditionalWeakTable<object, Entry> entries = new();
    private static FieldInfo? ragdollCharacter;
    private static PropertyInfo? cursor, limbPosition, dir;
    private static MethodInfo? rotateHead;
    private static readonly object?[] rotateArgs = new object?[1];
    private static int headAngleSites, rotateSites;
    private static long followed;

    internal static void Install(Assembly game, Harmony harmony)
    {
        Type TypeOf(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type anim = TypeOf("AnimController"), humanoid = TypeOf("HumanoidAnimController"), ragdoll = TypeOf("Ragdoll"),
            character = TypeOf("Character"), limb = TypeOf("Limb");
        ragdollCharacter = AccessTools.Field(ragdoll, "character") ?? throw new MissingFieldException(ragdoll.FullName, "character");
        cursor = AccessTools.Property(character, "CursorPosition") ?? throw new MissingMemberException(character.FullName, "CursorPosition");
        limbPosition = AccessTools.Property(limb, "Position") ?? throw new MissingMemberException(limb.FullName, "Position");
        dir = AccessTools.Property(ragdoll, "Dir") ?? throw new MissingMemberException(ragdoll.FullName, "Dir");
        rotateHead = AccessTools.DeclaredMethod(anim, "RotateHead", [limb]) ?? throw new MissingMethodException(anim.FullName, "RotateHead");
        if (rotateHead.ReturnType != typeof(void) || cursor.PropertyType != typeof(Vector2) || dir.PropertyType != typeof(float))
        {
            throw new InvalidOperationException("Unexpected head animation signatures.");
        }
        MethodInfo Required(Type type, string name) => AccessTools.DeclaredMethod(type, name, Type.EmptyTypes)
            ?? throw new MissingMethodException(type.FullName, name);
        // The large animation methods are patched rather than the small HeadAngle getter or RotateHead, which the JIT
        // may inline into them, past any patch on the small method itself.
        var transpiler = new HarmonyMethod(AccessTools.DeclaredMethod(typeof(HeadLook), nameof(Redirect)));
        harmony.Patch(Required(humanoid, "UpdateStanding"), transpiler: transpiler);
        harmony.Patch(Required(humanoid, "UpdateSwimming"), transpiler: transpiler);
        // On a ladder vanilla turns the head only while aiming; then it follows the look as well.
        harmony.Patch(Required(anim, "UpdateClimbing"), transpiler: transpiler);
        // Vanilla 1.15: HeadAngle is read twice each in UpdateStanding and UpdateSwimming, RotateHead called once in each
        // of the three methods.
        TestLog.Write(headAngleSites == 4 && rotateSites == 3
            ? "Head follows look ready."
            : $"Head follows look: found {headAngleSites} fixed head angle reads and {rotateSites} head turns (expected 4 and 3).");
    }

    /// <summary>
    /// Called by the renderer for each 3D player whose head follows their look this frame: their look elevation
    /// (radians) and the in-plane turn it gives their drawn ragdoll (radians, counter-clockwise).
    /// </summary>
    internal static void Note(object character, float pitch, float tilt)
    {
        Entry entry = entries.GetValue(character, static _ => new Entry());
        entry.Pitch = pitch;
        entry.Tilt = tilt;
        entry.At = Environment.TickCount64;
    }

    /// <summary>For <c>:3d head</c>: the setting, the patched call sites, and what <paramref name="character"/>'s head last aimed at.</summary>
    internal static string Describe(object? character)
    {
        string text = FormattableString.Invariant(
            $"Head follows look: {(RenderSettings.HeadFollowsLook ? "on" : "off")}; patched {headAngleSites} head angle reads and {rotateSites} head turns; {followed} head turns aimed at a 3D look since the last report.");
        followed = 0;
        if (character is null || !entries.TryGetValue(character, out Entry? entry)) { return text + " The player's head has not followed a look."; }
        long age = Environment.TickCount64 - entry.At;
        return text + FormattableString.Invariant(
            $" Player: look pitch {MathHelper.ToDegrees(entry.Pitch):F1}°, swim tilt {MathHelper.ToDegrees(entry.Tilt):F1}°, last head target {MathHelper.ToDegrees(entry.Target):F1}° (simulation plane), noted {age} ms ago{(age > StaleMilliseconds ? " (stale: vanilla head)" : "")}.");
    }

    private static IEnumerable<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo filter = AccessTools.DeclaredMethod(typeof(HeadLook), nameof(FilterHeadAngle));
        MethodInfo turn = AccessTools.DeclaredMethod(typeof(HeadLook), nameof(TurnHead));
        foreach (CodeInstruction instruction in instructions)
        {
            bool call = instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt;
            if (call && instruction.operand is MethodInfo { Name: "RotateHead" } method &&
                method.DeclaringType == rotateHead!.DeclaringType && method.GetParameters().Length == 1)
            {
                // this.RotateHead(head) -> HeadLook.TurnHead(this, head): same stack, same labels.
                instruction.opcode = OpCodes.Call;
                instruction.operand = turn;
                rotateSites++;
                yield return instruction;
                continue;
            }
            yield return instruction;
            if (call && instruction.operand is MethodInfo { Name: "get_HeadAngle" })
            {
                // this.HeadAngle -> HeadLook.FilterHeadAngle(this.HeadAngle, this)
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call, filter);
                headAngleSites++;
            }
        }
    }

    private static bool Following(object controller, out object? character, out Entry? entry)
    {
        entry = null;
        character = ragdollCharacter!.GetValue(controller);
        return character is not null && entries.TryGetValue(character, out entry) &&
            Environment.TickCount64 - entry.At <= StaleMilliseconds;
    }

    /// <summary>No fixed head angle for a character whose head follows their look, so vanilla turns it with RotateHead.</summary>
    private static float? FilterHeadAngle(float? angle, object controller) =>
        angle.HasValue && Following(controller, out _, out _) ? null : angle;

    private static void Rotate(object controller, object head)
    {
        rotateArgs[0] = head;
        try { rotateHead!.Invoke(controller, BindingFlags.DoNotWrapExceptions, null, rotateArgs, null); }
        finally { rotateArgs[0] = null; }
    }

    private static void TurnHead(object controller, object head)
    {
        if (!Following(controller, out object? character, out Entry? entry))
        {
            Rotate(controller, head);
            return;
        }
        // The look along the facing in the drawn (3D) plane, turned back by the renderer's swim tilt into the
        // simulation's plane, so the drawn head (and the lamp on it) ends up on the look.
        float facing = (float)dir!.GetValue(controller)! < 0f ? -1f : 1f;
        float angle = MathF.Atan2(MathF.Sin(entry!.Pitch), facing * MathF.Cos(entry.Pitch)) - entry.Tilt;
        entry.Target = angle;
        Vector2 look = new(MathF.Cos(angle), MathF.Sin(angle));
        Vector2 saved = (Vector2)cursor!.GetValue(character)!;
        try
        {
            // RotateHead only uses the direction from the head to the cursor (display units, like Limb.Position).
            cursor.SetValue(character, (Vector2)limbPosition!.GetValue(head)! + look * 100f);
            Rotate(controller, head);
            followed++;
        }
        finally { cursor.SetValue(character, saved); }
    }
}
