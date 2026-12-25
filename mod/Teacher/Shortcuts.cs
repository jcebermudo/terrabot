using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.Utils;
using Terraria;
using Terraria.GameContent.Achievements;
using Terraria.GameContent.UI.BigProgressBar;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Makes playing ahead fast: skips the game's work that can't change a grade. The same result with less work, so nothing
	/// here may change what happens in a fight. The "same" job checks that against the whole game.
	/// </summary>
	static class Shortcuts
	{
		/// <summary>No projectile slot from here on is in use, so the loops over all 1000 can stop here.</summary>
		internal static int ShotsEnd = Main.maxProjectiles;

		static bool Thinking => Headless.Thinking;

		internal static void Load()
		{
			Looks();
			Enemies();
			Shots();
			PlayerUpdate();
		}

		/// <summary>What nobody sees without a window. The return values are the game's own "nothing was made" slots.</summary>
		static void Looks()
		{
			ILContext.Manipulator nothing = il => new ILCursor(il).EmitRet();
			IL_Lighting.Clear += nothing;
			IL_Lighting.AddLight_int_int_float_float_float += nothing;
			IL_Player.ManageSpecialBiomeVisuals += nothing;
			IL_AchievementsHelper.HandleRunning += nothing;
			IL_AchievementsHelper.HandleSpecialEvent += nothing;
			IL_AchievementsHelper.HandleOnEquip += nothing;
			IL_Dust.NewDust += il => new ILCursor(il).EmitLdcI4(6000).EmitRet();
			IL_Gore.NewGore_IEntitySource_Vector2_Vector2_int_float += il => new ILCursor(il).EmitLdcI4(600).EmitRet();
			On_PopupText.NewText_PopupTextContext_Item_int_bool_bool += (_, _, _, _, _, _) => -1;
			On_CombatText.NewText_Rectangle_Color_string_bool_bool += (_, _, _, _, _, _) => 100;
			On_BigProgressBarSystem.TryTracking += (orig, self, npc) => !Thinking && orig(self, npc); // the boss's health bar
		}

		static void Enemies()
		{
			var npcs = new Action<NPC>[500];
			On_NPC.VanillaAI += (orig, self) => {
				if (Thinking) (npcs[self.aiStyle] ??= Only<NPC>("VanillaAI_Inner", self.aiStyle))(self);
				else orig(self);
			};
			ILContext.Manipulator headsOnly = il => { // which tiles a segment touches: only heads use it
				var code = new ILCursor(il);
				code.GotoNext(MoveType.After, i => i.MatchLdsfld<Main>("maxTilesY"), i => i.MatchStloc(out _));
				code.GotoNext(MoveType.After, i => i.MatchLdcI4(0)); // "it touches none"
				code.EmitLdarg0().EmitDelegate(OrSkip);
			};
			IL_NPC.AI_006_Worms += headsOnly;
			IL_NPC.AI_037_Destroyer += headsOnly;
			IL_NPC.UpdateNPC_BuffSetFlags += Skip<NPC>(AheadWithoutBuffs);
			IL_NPC.UpdateNPC_BuffClearExpiredBuffs += Skip<NPC>(AheadWithoutBuffs);
			IL_NPC.FindFrame += Skip<NPC>(AheadInWorm); // which picture to draw
			IL_NPC.UpdateNPC_Inner += Limit(256, OnePlayer); // every NPC and shot counts down its immunity to each player
			IL_NPC.CheckActive += Limit(255, OnePlayer); // and looks for the nearest player
			IL_NPC.TargetClosest += Limit(255, OnePlayer);
			IL_NPC.VanillaHitEffect += il => il.Body.InitLocals = false; // its thousands of variables needn't be cleared at every call
		}

		static void Shots()
		{
			var projectiles = new Action<Projectile>[500];
			On_Projectile.VanillaAI += (orig, self) => {
				if (Thinking) (projectiles[self.aiStyle] ??= Only<Projectile>("VanillaAI", self.aiStyle))(self);
				else orig(self);
			};
			IL_Projectile.Damage += il => { // a shot tries only the enemies near it, instead of all 200 slots
				var code = new ILCursor(il);
				int slot = -1;
				code.GotoNext(MoveType.After, i => i.MatchCallOrCallvirt<Projectile>("FindStardustDragonHeadOfOwner"));
				code.GotoNext(i => i.MatchLdcI4(0), i => i.MatchStloc(out slot), i => i.MatchBr(out _));
				code.Index++;
				code.EmitLdarg0().EmitDelegate(NextEnemyNear);
				code.GotoNext(MoveType.After, i => i.MatchLdloc(slot), i => i.MatchLdcI4(1), i => i.MatchAdd());
				code.EmitLdarg0().EmitDelegate(NextEnemyNear);
			};
			On_NPC.NewNPC += (orig, source, x, y, type, start, ai0, ai1, ai2, ai3, target) => {
				enemiesAt = 0; // has to be looked up again
				return orig(source, x, y, type, start, ai0, ai1, ai2, ai3, target);
			};
			IL_Projectile.Update += Limit(255, OnePlayer);
			IL_Projectile.AI_GetMyGroupIndexAndFillBlackList += Limit(Main.maxProjectiles, UsedShots);
			IL_Projectile.UpdateEnchantmentVisuals += Skip<Projectile>(Ahead);
			On_Projectile.NewProjectile_IEntitySource_float_float_float_float_int_int_float_int_float_float_float +=
				(orig, source, x, y, speedX, speedY, type, damage, knockBack, owner, ai0, ai1, ai2) => {
					int slot = orig(source, x, y, speedX, speedY, type, damage, knockBack, owner, ai0, ai1, ai2);
					ShotsEnd = Math.Max(ShotsEnd, slot + 1);
					return slot;
				};
		}

		/// <summary>The player's looks, and things that don't change within 2 seconds.</summary>
		static void PlayerUpdate()
		{
			On_Player.PlayerFrame += (orig, self) => { if (!Thinking) orig(self); };
			On_Player.UpdateDyes += (orig, self) => { if (!Thinking) orig(self); };
			On_Player.UpdateVisibleAccessories += (orig, self) => { if (!Thinking) orig(self); };
			On_Player.UpdateSocialShadow += (orig, self) => { if (!Thinking) orig(self); };
			On_Player.UpdatePet += (orig, self, i) => { if (!Thinking) orig(self, i); };
			On_Player.UpdatePetLight += (orig, self, i) => { if (!Thinking) orig(self, i); };
			On_Player.UpdateBiomes += (orig, self) => { if (!Thinking) orig(self); };
			On_Player.UpdateLuck += (orig, self) => { if (!Thinking) orig(self); };
			On_Player.PurgeDD2EnergyCrystals += (orig, self) => { if (!Thinking) orig(self); };
			On_Item.Clone += (orig, self) => Thinking ? self : orig(self); // copies of the held item, to draw it
			IL_Player.UpdateProjectileCaches += Limit(Main.maxProjectiles, UsedShots); // some armor and weapons need these counts
			On_Player.ResetProjectileCaches += (orig, self) => {
				if (Thinking) Array.Fill(self.ownedProjectileCounts, 0);
				else orig(self);
			};
		}

		/// <summary>Makes a method return at once when a condition holds. For small methods that run for every NPC or shot: an On_
		/// hook or a lambda takes longer there. The game's huge methods are slow to even enter, so those need the On_ hook.</summary>
		static ILContext.Manipulator Skip<T>(Func<T, bool> when) => il => {
			var code = new ILCursor(il);
			ILLabel go = code.DefineLabel();
			code.EmitLdarg0().EmitDelegate(when);
			code.EmitBrfalse(go).EmitRet().MarkLabel(go);
		};

		/// <summary>Ends a method's first loop over that many sooner.</summary>
		static ILContext.Manipulator Limit(int constant, Func<int, int> limit) => il => {
			var code = new ILCursor(il);
			code.GotoNext(MoveType.After, i => i.MatchLdcI4(constant) && i.Next.MatchBlt(out _));
			code.EmitDelegate(limit);
		};

		static bool Ahead(object _) => Thinking;
		static bool AheadWithoutBuffs(NPC npc) => Thinking && npc.buffType[0] == 0; // buffs fill the slots from 0
		static bool AheadInWorm(NPC npc) => Thinking && npc.aiStyle is NPCAIStyleID.Worm or NPCAIStyleID.TheDestroyer;
		static int OrSkip(int no, NPC npc) => Thinking && npc.type is NPCID.EaterofWorldsBody or NPCID.EaterofWorldsTail
			or NPCID.TheDestroyerBody or NPCID.TheDestroyerTail ? 1 : no;
		static int OnePlayer(int all) => Thinking ? 1 : all;
		static int UsedShots(int all) => Thinking ? ShotsEnd : all;

		/// <summary>
		/// A copy of one of the game's huge methods, one long "if (aiStyle == 1) ... else if (aiStyle == 2) ...", with only the
		/// part for one style. The whole one has thousands of variables, which are cleared at every call.
		/// </summary>
		static Action<T> Only<T>(string method, int style)
		{
			MethodInfo whole = typeof(T).GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
			using var copy = new DynamicMethodDefinition(whole);
			var body = copy.Definition.Body;
			body.InitLocals = false; // C# sets a variable before its use
			int choices = 0;
			foreach (Instruction i in body.Instructions) {
				if (!i.MatchLdarg(0) || !i.Next.MatchLdfld<T>("aiStyle"))
					continue;
				Instruction jump = i.Next.Next;
				bool number = jump.MatchLdcI4(out int other); // 0 isn't written out
				if (number) jump = jump.Next;
				bool? jumps = (number, jump.OpCode.Code) switch {
					(true, Code.Beq or Code.Beq_S) or (false, Code.Brfalse or Code.Brfalse_S) => style == other,
					(true, Code.Bne_Un or Code.Bne_Un_S) or (false, Code.Brtrue or Code.Brtrue_S) => style != other,
					_ => null
				};
				if (jumps == null)
					continue;
				choices++;
				for (Instruction part = i; part != jump; part = part.Next)
					(part.OpCode, part.Operand) = (OpCodes.Nop, null);
				(jump.OpCode, jump.Operand) = jumps.Value ? (OpCodes.Br, jump.Operand) : (OpCodes.Nop, null);
			}
			if (choices < 50) throw new Exception($"{method} isn't the list of styles it was");
			var used = new HashSet<Instruction>();
			var next = new Stack<Instruction>(new[] { body.Instructions[0] });
			while (next.TryPop(out Instruction i)) {
				if (!used.Add(i))
					continue;
				if (i.Operand is Instruction target) next.Push(target);
				if (i.Operand is Instruction[] targets) foreach (Instruction t in targets) next.Push(t);
				foreach (ExceptionHandler e in body.ExceptionHandlers.Where(e => e.TryStart == i))
					foreach (Instruction part in new[] { e.HandlerStart, e.FilterStart, e.HandlerEnd })
						if (part != null) next.Push(part);
				if (i.OpCode.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw)) next.Push(i.Next);
			}
			if (used.Any(i => i.MatchStfld<T>("aiStyle"))) { // it changes its style, so the choices above can be wrong
				using var all = new DynamicMethodDefinition(whole);
				return all.Generate().CreateDelegate<Action<T>>();
			}
			foreach (ExceptionHandler e in body.ExceptionHandlers.Where(e => !used.Contains(e.TryStart)).ToArray())
				body.ExceptionHandlers.Remove(e);
			Instruction[] kept = body.Instructions.Where(used.Contains).ToArray();
			body.Instructions.Clear();
			foreach (Instruction i in kept) body.Instructions.Add(i);
			var variables = kept.Select(i => i.Operand).OfType<VariableDefinition>().ToHashSet();
			foreach (VariableDefinition v in body.Variables.Skip(4).Reverse().ToArray()) // short instructions for the first 4 don't name them
				if (!variables.Contains(v)) body.Variables.Remove(v);
			return copy.Generate().CreateDelegate<Action<T>>();
		}

		static readonly Rectangle[] enemies = new Rectangle[Main.maxNPCs]; // one after the other, without the empty slots
		static readonly int[] slots = new int[Main.maxNPCs], before = new int[Main.maxNPCs + 1]; // their slots; how many come before a slot
		static long enemiesAt; // the play-ahead's tick they were looked up in

		/// <summary>The next slot, from this one on, with an NPC within 3 tiles of a shot. NPCs don't move while shots do.</summary>
		static int NextEnemyNear(int slot, Projectile shot)
		{
			if (!Thinking)
				return slot;
			if (enemiesAt != Teacher.Ticks) {
				enemiesAt = Teacher.Ticks;
				int count = 0;
				for (int i = 0; i < Main.maxNPCs; i++) {
					before[i] = count;
					if (Main.npc[i].active)
						(slots[count], enemies[count++]) = (i, Main.npc[i].Hitbox);
				}
				before[Main.maxNPCs] = count;
			}
			Rectangle reach = shot.Hitbox;
			reach.Inflate(48, 48); // more than the game adds to any hitbox
			for (int i = before[slot]; i < before[Main.maxNPCs]; i++)
				if (enemies[i].Intersects(reach))
					return slots[i];
			return Main.maxNPCs;
		}
	}
}
