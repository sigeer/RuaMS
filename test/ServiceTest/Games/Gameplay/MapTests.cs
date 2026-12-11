using Application.Core.Game.Life;
using Application.Core.Game.Maps;
using Application.Core.Game.Maps.Specials;
using Application.Core.Server.maps;
using tools;

namespace ServiceTest.Games.Gameplay
{
    public class MapTests
    {
        private async Task<IMap> LoadMap(int mapId)
        {
            var chr = await GameTestGlobal.TestServer.GetPlayer()!;
            var channel1 = chr.getChannelServer();
            return MapFactory.Instance.loadMapFromWz(mapId, channel1, null);
        }

        [Test]
        public async Task GetMap_Concurrent_LoadsOnlyOnce()
        {
            var chr = await GameTestGlobal.TestServer.GetPlayer()!;
            var manager = new MapManager(null, chr.getChannelServer());
            try
            {
                var results = await Task.WhenAll(Enumerable.Range(0, 8)
                    .Select(_ => Task.Run(() => manager.getMap(10000))));

                Assert.That(results.All(r => ReferenceEquals(r, results[0])), Is.True);
                Assert.That(manager.getMaps().Count, Is.EqualTo(1));
            }
            finally
            {
                await manager.DisposeAsync();
            }
        }

        [Test]
        [TestCase(10000, ExpectedResult = 3)]
        public async Task<int> SpawnNpc_Test(int mapId)
        {
            var map = await LoadMap(mapId);
            var objects = map.getMapObjects();
            foreach (var obj in objects)
            {
                if (obj is NPC npc)
                    Console.WriteLine(PacketCreator.spawnNPC(npc).ToString());
            }
            return objects.Count;
        }

        //[TestCase(103000201, 2)]
        //[Test]
        //public async Task MonsterRate_Test(int mapId, float rate)
        //{
        //    var mapManager = MockClient.OnlinedCharacter.getChannelServer().getMapFactory();
        //    MockClient.OnlinedCharacter.changeMap(mapId);
        //    var map = mapManager.getMap(mapId);

        //    var originalMonsterCount = map.countMonsters();

        //    var monsters = map.getAllMonsters();
        //    foreach (var monster in monsters)
        //    {
        //        map.damageMonster(MockClient.OnlinedCharacter, monster, int.MaxValue);
        //    }

        //    map.MonsterRate *= rate;

        //    await Task.Delay(6000);
        //    Server.getInstance().forceUpdateCurrentTime();
        //    mapManager.updateMaps();

        //    // 1个人在地图时只会生成0.75的怪物（每多一个人+0.05）
        //    Assert.That(map.countMonsters(), Is.EqualTo(originalMonsterCount * rate * 0.75));
        //}

        [Test]
        public async Task NPC_Test()
        {
            var npcId = 2000;

            var map = await LoadMap(20000);
            var mapNPC = map.getNPCById(npcId);
            Assert.That(mapNPC?.getMap() is not null);
        }

        [Test]
        [TestCase(107000300)]
        [TestCase(10000)]
        public async Task LoadMapFromWZ_Test(int mapId)
        {
            try
            {
                await LoadMap(mapId);
            }
            catch (Exception ex)
            {
                Assert.Fail($"LoadMap threw exception: {ex.Message}");
            }
        }

        [Test]
        public async Task MonsterCarnivalMap_Test()
        {
            List<int> cpqMaps = [980000101,
                980000201,
                980000301,
                980000401,
                980000501,
                980000601,
                980031100,
                980032100,
                980033100];

            foreach (var mapId in cpqMaps)
            {
                Assert.That((await LoadMap(mapId)) is ICPQMap);
            }
        }

        [Test]
        public async Task ChangeMap_Test()
        {
            var curMapId = 200082300;
            var nextMapId = 230010000;

            var chr = await GameTestGlobal.TestServer.GetPlayer();
            var mapManager = chr.getChannelServer().getMapFactory();

            var curMap = mapManager.getMap(curMapId);
            var nextMap = mapManager.getMap(nextMapId);

            await chr.changeMap(curMap);
            await chr.changeMap(nextMap);
            await Task.Delay(1000);

            Assert.Pass();
        }

        [Test]
        public async Task MapItemInfo()
        {
            var mapId = 103000201;

            var chr = await GameTestGlobal.TestServer.GetPlayer()!;
            // 怪物由 MapleMap.OnTick → respawn() 生成，必须使用被 MapManager 管理的实例
            var map = chr.getChannelServer().getMapFactory().getMap(mapId);

            await chr.changeMap(map, map.getPortal(0));
            chr.setMapTransitionComplete();

            await Task.Delay(2000);

            await map.ProcessMonster(async m =>
            {
                await m.DamageBy(chr, int.MaxValue, 0);
            });

            var items = map.getItems();
            Assert.That(items.Count > 0);

            var mapItem = items[0];
            Assert.That(mapItem.MapModel is not null);
        }

        //[Test]
        //public void MobRateChange_Test()
        //{
        //    var map = LoadMap(10000);

        //    Assert.That(map.ActualMonsterRate, Is.EqualTo(map.getWorldServer().MobRate));
        //    map.getWorldServer().MobRate = 2;
        //    Assert.That(map.ActualMonsterRate, Is.EqualTo(map.getWorldServer().MobRate));
        //    map.MonsterRate = 0.5f;
        //    Assert.That(map.ActualMonsterRate, Is.EqualTo(1));
        //}
    }
}
