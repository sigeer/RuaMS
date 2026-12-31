namespace Application.Shared.Battle
{
    public enum AttackIndex: sbyte
    {
        /// <summary>
        /// attack1/2/...
        /// </summary>
        Maigic = 0,
        /// <summary>
        /// 碰撞
        /// </summary>
        Physical = -1,

        /// <summary>
        /// 伤害反击。v83 客户端不会上报此值（反伤本地显示路径不发包），
        /// 仅用于服务端 → 客户端（PacketCreator.DamagePlayerFromCounter）
        /// </summary>
        Counter = -2,
        /// <summary>
        /// 地图障碍/陷阱、雪球、摔落等无怪物伤害（客户端 CUserLocal::SetDamaged 无怪物分支固定上报 -3）
        /// </summary>
        Obstacle = -3,
    }
}
