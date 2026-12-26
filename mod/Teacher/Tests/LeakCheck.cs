using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Terraria;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Finds what a play-ahead leaves behind: a fingerprint of the game's static fields, and of every object reachable from
	/// them, taken before a play-ahead and after the fight was put back. Slow, only for the check.
	/// </summary>
	static class LeakCheck
	{
		const int MaxDepth = 6;

		/// <summary>What planning may leave behind, because the game sets it again before it uses it, or only shows it.</summary>
		static readonly string[] Harmless = {
			// Filled again before each use, or a count of the changes to a list
			"Collision._cacheForConveyorBelts", "EnemyFilter.checkedTick", "Shortcuts.enemies", "Shortcuts.slots", "Shortcuts.before", "Shortcuts.ShotsEnd",
			"DelegateMethods.tilecut_0", "DelegateMethods.tileCutIgnore", "TileCutIgnore.None", "Main.projectileIdentity",
			"Main.player[0]._projectilesToInteractWith._version", "Main.player[0].TouchedTiles._version", "LockOnHelper._targets._version",
			// The mouse and what it holds. Nobody uses it here
			"Player.tileTargetX", "Player.tileTargetY", "Player.FlexibleWandCycleOffset", "Main.player[0].inventory[58]", "PlayerInput.MouseInModdedUI._version",
			// Only to look at: dust, the crafting menu, a costume's glow, the panel
			"Main.dust[6000]", "Main.gore[600]", "Recipe._ownedItems", "Main.player[0].modPlayers[1].ShaderStrength", "Main.player[0].modPlayers[1]._auraTime",
			"AutoCombat.Status",
			// Pressure plates, which no arena has, and playing online
			"PressurePlateHelper.PlayerLastPosition", "NetMessage._lastLegacyStrike",
		};

		public static Dictionary<string, long> Fingerprint()
		{
			var found = new Dictionary<string, long>();
			var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
			var queue = new Queue<(object, string, int)>();
			foreach (Type type in typeof(Main).Assembly.GetTypes().Concat(typeof(LeakCheck).Assembly.GetTypes())) {
				if (type.ContainsGenericParameters || type.Namespace?.StartsWith("Terraria") != true && type.Assembly != typeof(LeakCheck).Assembly
					|| type.Name.Contains("ContentSamples") || type.Name.Contains("Stopwatch") || type.Name.StartsWith("Teacher") || type.Name.StartsWith("Snapshot") || type.Name.StartsWith("Saved"))
					continue;
				foreach (FieldInfo field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
					if (!field.IsLiteral && !field.FieldType.IsPointer && !field.FieldType.IsByRefLike)
						try { Add(field.GetValue(null), type.Name + "." + field.Name, 0); } catch (Exception) { }
			}
			while (queue.TryDequeue(out var next)) {
				var (value, path, depth) = next;
				if (value is Array array) {
					if (IsPlain(array.GetType().GetElementType()))
						found[path] = Hash(array);
					else if (array.Rank == 1)
						for (int i = 0; i < array.Length; i++)
							Add(array.GetValue(i), $"{path}[{i}]", depth);
					continue;
				}
				if (value is Projectile { active: false } or NPC { active: false }) { // the game fills an empty slot anew, except for the direction
					(found[path + ".active"], found[path + ".direction"]) = (0, ((Entity)value).direction);
					continue;
				}
				foreach (FieldInfo field in Snapshot.FieldsOf(value.GetType()))
					if (!field.FieldType.IsPointer && !field.FieldType.IsByRefLike)
						Add(field.GetValue(value), path + "." + field.Name, depth + 1);
			}
			void Tiles<T>() where T : unmanaged, ITileData
			{
				var hash = new HashCode();
				hash.AddBytes(MemoryMarshal.AsBytes<T>(Main.tile.GetData<T>()));
				found["Main.tile, " + typeof(T).Name] = hash.ToHashCode();
			}
			Tiles<TileTypeData>();
			Tiles<WallTypeData>();
			Tiles<LiquidData>();
			Tiles<TileWallWireStateData>();
			Tiles<TileWallBrightnessInvisibilityData>();
			return found;

			void Add(object value, string path, int depth)
			{
				if (value == null) { found[path] = 0; return; }
				Type type = value.GetType();
				if (IsPlain(type)) { found[path] = value.GetHashCode(); return; }
				if (value is string text) { found[path] = text.GetHashCode(); return; }
				if (value is Delegate or Type or MemberInfo or System.Threading.Thread or Assembly || depth > MaxDepth
					|| type.Namespace?.StartsWith("System.") == true && !type.Namespace.StartsWith("System.Collections"))
					return;
				if (!type.IsValueType) {
					found[path + "&"] = RuntimeHelpers.GetHashCode(value);
					if (!seen.Add(value)) return;
				}
				queue.Enqueue((value, path, depth));
			}
		}

		static bool IsPlain(Type type) => type.IsPrimitive || type.IsEnum || type.IsValueType && type.Namespace == "Microsoft.Xna.Framework" || type == typeof(decimal);

		static long Hash(Array array)
		{
			var hash = new HashCode();
			foreach (object item in array) hash.Add(item);
			return hash.ToHashCode();
		}

		public static IEnumerable<string> Differences(Dictionary<string, long> before, Dictionary<string, long> after) =>
			before.Keys.Union(after.Keys).Where(key => !(before.TryGetValue(key, out long old) && after.TryGetValue(key, out long now) && old == now)
				&& !Harmless.Any(key.StartsWith));
	}
}
