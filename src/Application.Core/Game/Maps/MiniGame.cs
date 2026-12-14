/*
	This file is part of the OdinMS Maple Story Server
    Copyright (C) 2008 Patrick Huy <patrick.huy@frz.cc>
		       Matthias Butz <matze@odinms.de>
		       Jan Christian Meyer <vimes@odinms.de>

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU Affero General Public License as
    published by the Free Software Foundation version 3 as published by
    the Free Software Foundation. You may not use, modify or distribute
    this program under any other version of the GNU Affero General Public
    License.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU Affero General Public License for more details.

    You should have received a copy of the GNU Affero General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/


using tools;

namespace Application.Core.Game.Maps;

/**
 * @author Matze
 * @author Ronan (HeavenMS)
 */
public class MiniGame : AbstractMapObject
{
    private Player owner;
    private Player? visitor;
    private string password;
    private MiniGameType GameType = MiniGameType.UNDEFINED;
    private int piecetype;
    private int inprogress = 0;
    private int[] piece = new int[250];
    private List<int> list4x3 = new();
    private List<int> list5x4 = new();
    private List<int> list6x5 = new();
    private string description;
    private int loser = 1;
    private int firstslot = 0;
    private int visitorpoints = 0, visitorscore = 0, visitorforfeits = 0, lastvisitor = -1;
    private int ownerpoints = 0, ownerscore = 0, ownerforfeits = 0;
    private bool visitorquit, ownerquit;
    private long nextavailabletie = 0;
    private int matchestowin = 0;
    private readonly List<(int Slot, int Side)> moves = new();
    private int retreatFrom = -1;
    private int retreatUsed = 0;



    public enum MiniGameResult
    {
        WIN, LOSS, TIE
    }

    public MiniGame(Player owner, string description, string password, byte gameType, int pieceType) : base(owner.MapModel, owner.getPosition())
    {
        this.owner = owner;
        this.description = description;
        this.password = password;
        setGameType((MiniGameType)gameType);
        setPieceType(pieceType);
    }

    public string getPassword()
    {
        return password;
    }

    public bool checkPassword(string sentPw)
    {
        return password.Length == 0 || sentPw.Equals(password, StringComparison.OrdinalIgnoreCase);
    }

    public bool hasFreeSlot()
    {
        return visitor == null;
    }

    public bool isOwner(Player chr)
    {
        return owner.Equals(chr);
    }

    public async Task addVisitor(Player challenger)
    {
        visitor = challenger;
        if (lastvisitor != challenger.getId())
        {
            ownerscore = 0;
            ownerforfeits = 0;

            visitorscore = 0;
            visitorforfeits = 0;
            lastvisitor = challenger.getId();
        }

        var owner = getOwner();
        if (GameType == MiniGameType.OMOK)
        {
            await owner.SendPacket(PacketCreator.getMiniGameNewVisitor(this, challenger, 1));
            await owner.getMap().broadcastMessage(PacketCreator.addOmokBox(owner, 2, 0));
        }
        else if (GameType == MiniGameType.MATCH_CARD)
        {
            await owner.SendPacket(PacketCreator.getMatchCardNewVisitor(this, challenger, 1));
            await owner.getMap().broadcastMessage(PacketCreator.addMatchCardBox(owner, 2, 0));
        }
    }

    public async Task closeRoom(bool forceClose)
    {
        await owner.getMap().broadcastMessage(PacketCreator.removeMinigameBox(owner));

        if (forceClose)
        {
            await broadcastToOwner(PacketCreator.getMiniGameClose(false, 4));
        }
        await broadcastToVisitor(PacketCreator.getMiniGameClose(true, 3));

        if (visitor != null)
        {
            visitor.setMiniGame(null);
            visitor = null;
        }

        owner.setMiniGame(null);
        owner = null;
    }

    public async Task removeVisitor(bool forceClose, Player challenger)
    {
        if (visitor == challenger)
        {
            if (isMatchInProgress())
            { // owner is winner if visitor leave in progress
                await minigameMatchOwnerWins(true);
            }
            if (forceClose)
            {
                await visitor.SendPacket(PacketCreator.getMiniGameClose(true, 4));
            }

            challenger.setMiniGame(null);
            visitor = null;

            await getOwner().SendPacket(PacketCreator.getMiniGameRemoveVisitor());
            if (GameType == MiniGameType.OMOK)
            {
                await getOwner().getMap().broadcastMessage(PacketCreator.addOmokBox(owner, 1, 0));
            }
            else if (GameType == MiniGameType.MATCH_CARD)
            {
                await getOwner().getMap().broadcastMessage(PacketCreator.addMatchCardBox(owner, 1, 0));
            }
        }
    }

    public bool isVisitor(Player challenger)
    {
        return visitor == challenger;
    }

    public async Task broadcastToOwner(Packet packet)
    {
        var c = owner.getClient();
        if (c != null)
        {
            await c.SendPacket(packet);
        }
    }

    public async Task broadcastToVisitor(Packet packet)
    {
        if (visitor != null)
        {
            await visitor.SendPacket(packet);
        }
    }

    public void setFirstSlot(int type)
    {
        firstslot = type;
    }

    public int getFirstSlot()
    {
        return firstslot;
    }

    private async Task updateMiniGameBox()
    {
        await getOwner().getMap().broadcastMessage(PacketCreator.addOmokBox(owner, visitor != null ? 2 : 1, inprogress));
    }

    private bool minigameMatchFinish()
    {
        if (isMatchInProgress())
        {
            inprogress = 0;
            return true;
        }
        else
        {
            return false;
        }
    }

    private async Task minigameMatchFinished()
    {
        await updateMiniGameBox();

        if (ownerquit)
        {
            await owner.closeMiniGame(true);
        }
        else if (visitorquit)
        {
            visitor?.closeMiniGame(true);
        }
    }

    public void minigameMatchStarted()
    {
        inprogress = 1;
        ownerquit = false;
        visitorquit = false;
        moves.Clear();
        retreatFrom = -1;
        retreatUsed = 0;
    }

    int SideOf(Player chr) => isOwner(chr) ? 0 : 1;

    /// <summary>
    /// 五子棋悔棋：一局只能各用一次，且对方没有待答复的请求。
    /// </summary>
    public bool RequestRetreat(Player chr)
    {
        int side = SideOf(chr);
        if (!isOmok() || !isMatchInProgress() || retreatFrom != -1 || (retreatUsed & (1 << side)) != 0)
        {
            return false;
        }
        if (!moves.Any(m => m.Side == side))
        {
            return false;
        }
        retreatFrom = side;
        return true;
    }

    public bool IsAskedToRetreat(Player chr)
    {
        return retreatFrom != -1 && retreatFrom != SideOf(chr);
    }

    /// <summary>
    /// 同意悔棋：撤回到请求方最近的一手（含），返回 {撤下棋子数, 请求方}。
    /// </summary>
    public int[] AcceptRetreat()
    {
        int side = retreatFrom, count = 0;
        while (moves.Count > 0)
        {
            var move = moves[^1];
            moves.RemoveAt(moves.Count - 1);
            piece[move.Slot] = 0;
            count++;
            if (move.Side == side)
            {
                break;
            }
        }
        retreatUsed |= 1 << side;
        retreatFrom = -1;
        return [count, side];
    }

    /// <summary>
    /// 拒绝悔棋，返回请求方。
    /// </summary>
    public int DenyRetreat()
    {
        int side = retreatFrom;
        retreatFrom = -1;
        return side;
    }

    public void setQuitAfterGame(Player player, bool quit)
    {
        if (isOwner(player))
        {
            ownerquit = quit;
        }
        else
        {
            visitorquit = quit;
        }
    }

    public bool isMatchInProgress()
    {
        return inprogress != 0;
    }

    public void denyTie(Player chr)
    {
        if (isOwner(chr))
        {
            inprogress |= 1 << 1;
        }
        else
        {
            inprogress |= 1 << 2;
        }
    }

    public bool isTieDenied(Player chr)
    {
        if (isOwner(chr))
        {
            return (inprogress >> 2) % 2 == 1;
        }
        else
        {
            return (inprogress >> 1) % 2 == 1;
        }
    }

    public async Task minigameMatchOwnerWins(bool forfeit)
    {
        if (!minigameMatchFinish())
        {
            return;
        }

        owner.setMiniGamePoints(visitor, 1, isOmok());

        if (visitorforfeits < 4 || !forfeit)
        {
            ownerscore += 50;
        }
        visitorscore += 15 * (forfeit ? -1 : 1);
        if (forfeit)
        {
            visitorforfeits++;
        }

        await broadcast(PacketCreator.getMiniGameOwnerWin(this, forfeit));

        await minigameMatchFinished();
    }

    public async Task minigameMatchVisitorWins(bool forfeit)
    {
        if (!minigameMatchFinish())
        {
            return;
        }

        owner.setMiniGamePoints(visitor, 2, isOmok());

        if (ownerforfeits < 4 || !forfeit)
        {
            visitorscore += 50;
        }
        ownerscore += 15 * (forfeit ? -1 : 1);
        if (forfeit)
        {
            ownerforfeits++;
        }

        await broadcast(PacketCreator.getMiniGameVisitorWin(this, forfeit));

        await minigameMatchFinished();
    }

    public async Task minigameMatchDraw()
    {
        if (!minigameMatchFinish())
        {
            return;
        }

        owner.setMiniGamePoints(visitor, 3, isOmok());

        long timeNow = owner.Client.CurrentServer.Node.getCurrentTime();
        if (nextavailabletie <= timeNow)
        {
            visitorscore += 10;
            ownerscore += 10;

            nextavailabletie = timeNow + 5 * 60 * 1000;
        }

        await broadcast(PacketCreator.getMiniGameTie(this));

        await minigameMatchFinished();
    }

    public async Task setOwnerPoints()
    {
        ownerpoints++;
        if (ownerpoints + visitorpoints == matchestowin)
        {
            if (ownerpoints == visitorpoints)
            {
                await minigameMatchDraw();
            }
            else if (ownerpoints > visitorpoints)
            {
                await minigameMatchOwnerWins(false);
            }
            else
            {
                await minigameMatchVisitorWins(false);
            }
            ownerpoints = 0;
            visitorpoints = 0;
        }
    }

    public async Task setVisitorPoints()
    {
        visitorpoints++;
        if (ownerpoints + visitorpoints == matchestowin)
        {
            if (ownerpoints > visitorpoints)
            {
                await minigameMatchOwnerWins(false);
            }
            else if (visitorpoints > ownerpoints)
            {
                await minigameMatchVisitorWins(false);
            }
            else
            {
                await minigameMatchDraw();
            }
            ownerpoints = 0;
            visitorpoints = 0;
        }
    }

    public void setMatchesToWin(int type)
    {
        matchestowin = type;
    }

    public void setPieceType(int type)
    {
        if (GameType == MiniGameType.OMOK)
        {
            if (type > 11)
            {
                type = 11;
            }
            else if (type < 0)
            {
                type = 0;
            }
        }
        if (GameType == MiniGameType.MATCH_CARD)
        {
            if (type > 2)
            {
                type = 2;
            }
            else if (type < 0)
            {
                type = 0;
            }

            if (type == 0)
            {
                setMatchesToWin(6);
            }
            else if (type == 1)
            {
                setMatchesToWin(10);
            }
            else if (type == 2)
            {
                setMatchesToWin(15);
            }

            if (matchestowin == 6)
            {
                for (int i = 0; i < 6; i++)
                {
                    list4x3.Add(i);
                    list4x3.Add(i);
                }
            }
            else if (matchestowin == 10)
            {
                for (int i = 0; i < 10; i++)
                {
                    list5x4.Add(i);
                    list5x4.Add(i);
                }
            }
            else
            {
                for (int i = 0; i < 15; i++)
                {
                    list6x5.Add(i);
                    list6x5.Add(i);
                }
            }
        }
        piecetype = type;
    }

    public int getPieceType()
    {
        return piecetype;
    }

    public void setGameType(MiniGameType game)
    {
        GameType = game;
    }

    public MiniGameType getGameType()
    {
        return GameType;
    }

    public bool isOmok()
    {
        return GameType.Equals(MiniGameType.OMOK);
    }

    public void shuffleList()
    {
        if (matchestowin == 6)
        {
            Collections.shuffle(list4x3);
        }
        else if (matchestowin == 10)
        {
            Collections.shuffle(list5x4);
        }
        else
        {
            Collections.shuffle(list6x5);
        }
    }

    public int getCardId(int slot)
    {
        int cardid;
        if (matchestowin == 6)
        {
            cardid = list4x3.get(slot);
        }
        else if (matchestowin == 10)
        {
            cardid = list5x4.get(slot);
        }
        else
        {
            cardid = list6x5.get(slot);
        }
        return cardid;
    }

    public int getMatchesToWin()
    {
        return matchestowin;
    }

    public void setLoser(int type)
    {
        loser = type;
    }

    public int getLoser()
    {
        return loser;
    }

    public async Task broadcast(Packet packet)
    {
        await broadcastToOwner(packet);
        await broadcastToVisitor(packet);
    }

    public async Task chat(IChannelClient c, string chat)
    {
        await broadcast(PacketCreator.getPlayerShopChat(c.OnlinedCharacter, chat, isOwner(c.OnlinedCharacter)));
    }

    public async Task SendGameInfo(IChannelClient c)
    {
        if (GameType == MiniGameType.OMOK)
            await sendOmok(c, piecetype);
        if (GameType == MiniGameType.MATCH_CARD)
            await sendMatchCard(c, piecetype);
    }
    public async Task sendOmok(IChannelClient c, int type)
    {
        await c.SendPacket(PacketCreator.getMiniGame(c, this, isOwner(c.OnlinedCharacter), type));
    }

    public async Task sendMatchCard(IChannelClient c, int type)
    {
        await c.SendPacket(PacketCreator.getMatchCard(c, this, isOwner(c.OnlinedCharacter), type));
    }

    public Player getOwner()
    {
        return owner;
    }

    public Player getVisitor()
    {
        return visitor;
    }

    public async Task setPiece(int move1, int move2, int type, Player chr)
    {
        int slot = move2 * 15 + move1 + 1;
        if (piece[slot] == 0)
        {
            piece[slot] = type;
            moves.Add((slot, SideOf(chr)));
            retreatFrom = -1;
            await broadcast(PacketCreator.getMiniGameMoveOmok(this, move1, move2, type));
            for (int y = 0; y < 15; y++)
            {
                for (int x = 0; x < 11; x++)
                {
                    if (searchCombo(x, y, type))
                    {
                        if (isOwner(chr))
                        {
                            await minigameMatchOwnerWins(false);
                            setLoser(0);
                        }
                        else
                        {
                            await minigameMatchVisitorWins(false);
                            setLoser(1);
                        }
                        for (int y2 = 0; y2 < 15; y2++)
                        {
                            for (int x2 = 0; x2 < 15; x2++)
                            {
                                int slot2 = y2 * 15 + x2 + 1;
                                piece[slot2] = 0;
                            }
                        }
                    }
                }
            }
            for (int y = 0; y < 15; y++)
            {
                for (int x = 4; x < 15; x++)
                {
                    if (searchCombo2(x, y, type))
                    {
                        if (isOwner(chr))
                        {
                            await minigameMatchOwnerWins(false);
                            setLoser(0);
                        }
                        else
                        {
                            await minigameMatchVisitorWins(false);
                            setLoser(1);
                        }
                        for (int y2 = 0; y2 < 15; y2++)
                        {
                            for (int x2 = 0; x2 < 15; x2++)
                            {
                                int slot2 = y2 * 15 + x2 + 1;
                                piece[slot2] = 0;
                            }
                        }
                    }
                }
            }
        }
    }

    private bool searchCombo(int x, int y, int type)
    {
        int slot = y * 15 + x + 1;
        for (int i = 0; i < 5; i++)
        {
            if (piece[slot + i] == type)
            {
                if (i == 4)
                {
                    return true;
                }
            }
            else
            {
                break;
            }
        }
        for (int j = 15; j < 17; j++)
        {
            for (int i = 0; i < 5; i++)
            {
                if (piece[slot + i * j] == type)
                {
                    if (i == 4)
                    {
                        return true;
                    }
                }
                else
                {
                    break;
                }
            }
        }
        return false;
    }

    private bool searchCombo2(int x, int y, int type)
    {
        int slot = y * 15 + x + 1;
        for (int j = 14; j < 15; j++)
        {
            for (int i = 0; i < 5; i++)
            {
                if (piece[slot + i * j] == type)
                {
                    if (i == 4)
                    {
                        return true;
                    }
                }
                else
                {
                    break;
                }
            }
        }
        return false;
    }

    public string getDescription()
    {
        return description;
    }

    public int getOwnerScore()
    {
        return ownerscore;
    }

    public int getVisitorScore()
    {
        return visitorscore;
    }

    public override MapObjectType getType()
    {
        return MapObjectType.MINI_GAME;
    }
}


public enum MiniGameType
{
    UNDEFINED = 0, OMOK = 1, MATCH_CARD = 2
}