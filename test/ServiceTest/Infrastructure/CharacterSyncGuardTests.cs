using Application.Core.Login.Datas;

namespace ServiceTest.Infrastructure;

/// <summary>
/// 中心服拒绝「已下线角色被迟到快照写回在线」的判定。
/// </summary>
public class CharacterSyncGuardTests
{
    [TestCase(true, 3, true)]
    [TestCase(true, -1, true)]
    [TestCase(true, 0, false)]
    [TestCase(false, 3, false)]
    [TestCase(false, 0, false)]
    public void IsStaleOfflineSync(bool loggedOut, int incomingChannel, bool expected)
    {
        Assert.That(CharacterManager.IsStaleOfflineSync(loggedOut, incomingChannel), Is.EqualTo(expected));
    }
}
