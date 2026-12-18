using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace TerrabotStateTracker
{
	// Please read https://github.com/tModLoader/tModLoader/wiki/Basic-tModLoader-Modding-Guide#mod-skeleton-contents for more information about the various files in a mod.
	public class TerrabotStateTracker : Mod
	{
		internal void RequestBossSpawn(int bossIndex)
		{
			if (Main.netMode == Terraria.ID.NetmodeID.MultiplayerClient) {
				ModPacket packet = GetPacket();
				packet.Write((byte)bossIndex);
				packet.Send();
				return;
			}

			SpawnBoss(Main.myPlayer, bossIndex);
		}

		public override void HandlePacket(BinaryReader reader, int whoAmI)
		{
			int bossIndex = reader.ReadByte();
			if (Main.netMode != Terraria.ID.NetmodeID.Server || whoAmI < 0 || whoAmI >= Main.maxPlayers)
				return;

			SpawnBoss(whoAmI, bossIndex);
		}

		static void SpawnBoss(int playerIndex, int bossIndex)
		{
			if (bossIndex < 0 || bossIndex >= BossNpcTypes.Length || playerIndex < 0 || playerIndex >= Main.maxPlayers)
				return;

			Player player = Main.player[playerIndex];
			if (!player.active || player.dead)
				return;

			int npcType = BossNpcTypes[bossIndex];
			Vector2 offset = new Vector2(player.direction == 0 ? 1 : player.direction, -0.35f) * 600f;
			Vector2 spawnAt = player.Center + offset;
			IEntitySource source = player.GetSource_Misc("TerrabotBossSpawner");

			if (bossIndex == 1) {
				int headIndex = NPC.NewNPC(source, (int)spawnAt.X, (int)spawnAt.Y, npcType, Target: playerIndex);
				if (headIndex >= 0 && headIndex < Main.maxNPCs) {
					NPC head = Main.npc[headIndex];
					head.GetGlobalNPC<TerrabotEaterBiomeGlobalNPC>().IgnoreBiomeRequirement = true;
					head.netUpdate = true;
				}
			}
			else if (bossIndex == 4) {
				NPC.NewNPC(source, (int)(player.Center.X - 350f), (int)(player.Center.Y - 200f), NPCID.Retinazer, Target: playerIndex);
				NPC.NewNPC(source, (int)(player.Center.X + 350f), (int)(player.Center.Y - 200f), NPCID.Spazmatism, Target: playerIndex);
			}
			else if (bossIndex == 5) {
				// The Destroyer's segmented body is initialized by Terraria's normal boss spawn path.
				NPC.SpawnOnPlayer(playerIndex, npcType);
			}
			else {
				NPC.NewNPC(source, (int)spawnAt.X, (int)spawnAt.Y, npcType, Target: playerIndex);
			}

			if (Main.netMode != Terraria.ID.NetmodeID.Server && bossIndex < StateDebugOverlay.BossNames.Length)
				Main.NewText($"Spawned {StateDebugOverlay.BossNames[bossIndex]}", Color.LightGreen);
		}

		internal static readonly int[] BossNpcTypes = {
			NPCID.EyeofCthulhu,
			NPCID.EaterofWorldsHead,
			NPCID.SkeletronHead,
			NPCID.WallofFlesh,
			NPCID.Retinazer,
			NPCID.TheDestroyer,
			NPCID.SkeletronPrime,
			NPCID.Plantera,
			NPCID.Golem,
			NPCID.CultistBoss,
			NPCID.MoonLordCore,
		};
	}

	/// <summary>Lets Eater of Worlds summoned by the debug spawner fight outside Corruption/Crimson.</summary>
	public class TerrabotEaterBiomeGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		internal bool IgnoreBiomeRequirement;
		Player spoofedPlayer;
		bool originalZoneCorrupt;

		public override bool PreAI(NPC npc)
		{
			RestoreBiome();
			if (!IgnoreBiomeRequirement || npc.type != NPCID.EaterofWorldsHead || npc.target < 0 || npc.target >= Main.maxPlayers)
				return true;

			Player target = Main.player[npc.target];
			if (!target.active || target.dead)
				return true;

			spoofedPlayer = target;
			originalZoneCorrupt = target.ZoneCorrupt;
			target.ZoneCorrupt = true;
			return true;
		}

		public override void PostAI(NPC npc) => RestoreBiome();

		public override void OnKill(NPC npc) => RestoreBiome();

		public override void SendExtraAI(NPC npc, BitWriter bitWriter, BinaryWriter binaryWriter) =>
			bitWriter.WriteBit(IgnoreBiomeRequirement);

		public override void ReceiveExtraAI(NPC npc, BitReader bitReader, BinaryReader binaryReader) =>
			IgnoreBiomeRequirement = bitReader.ReadBit();

		void RestoreBiome()
		{
			if (spoofedPlayer == null)
				return;

			spoofedPlayer.ZoneCorrupt = originalZoneCorrupt;
			spoofedPlayer = null;
		}
	}
}
