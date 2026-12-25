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
			before.Where(b => !after.TryGetValue(b.Key, out long now) || now != b.Value).Select(b => b.Key)
				.Concat(after.Keys.Where(k => !before.ContainsKey(k)).Select(k => "new: " + k));
	}
}
