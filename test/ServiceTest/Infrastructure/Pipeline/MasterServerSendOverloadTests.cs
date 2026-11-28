using Application.Core.Login;
using Application.Core.Login.Commands;

namespace ServiceTest.Infrastructure.Pipeline;

/// <summary>
/// <c>MasterServer.Send</c> 的重载消解。
/// <para>
/// 这类问题编译期看不出来：<c>Send(ctx =&gt; ctx.Foo(), name)</c> 里 <c>Foo</c> 返回 <c>Task</c> 时，
/// 如果只有 <c>Send&lt;T&gt;(Func&lt;MasterServer, Task&lt;T&gt;&gt;, string?)</c> 这一个带 name 的重载，
/// 编译器会令 T = Task 得到 <c>Task&lt;Task&gt;</c>，调用方 await 到的是外层，
/// 真正的命令在内部第一个 await 处就"完成"了，后续逻辑仍在跑而调用方已经往下走。
/// </para>
/// </summary>
public class MasterServerSendOverloadTests
{
    [Test]
    public void Send_with_name_and_Task_returning_lambda_returns_plain_Task()
    {
        var overloads = typeof(MasterServer)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(m => m.Name == "Send")
            .ToArray();

        Assert.That(overloads, Is.Not.Empty, "MasterServer 上应存在 Send 重载");

        var plainTaskWithName = overloads.Where(m =>
        {
            if (m.IsGenericMethodDefinition)
                return false;

            var ps = m.GetParameters();
            if (ps.Length != 2)
                return false;

            var first = ps[0].ParameterType;
            return first.IsGenericType
                && first.GetGenericTypeDefinition() == typeof(Func<,>)
                && first.GetGenericArguments()[0] == typeof(MasterServer)
                && first.GetGenericArguments()[1] == typeof(Task);
        }).ToArray();

        Assert.That(plainTaskWithName, Has.Length.EqualTo(1),
            "必须存在且仅存在一个非泛型的 Send(Func<MasterServer, Task>, string?) 重载；" +
            "缺少它会让 Send(ctx => ctx.DoAsync(), name) 落到 Send<Task> 上并返回 Task<Task>。");

        Assert.That(plainTaskWithName[0].ReturnType, Is.EqualTo(typeof(Task)),
            "该重载必须返回 Task（而不是 Task<Task>）");
    }

    [Test]
    public async Task AsyncMasterDelegateCommand_runs_and_keeps_name()
    {
        var executed = false;
        var command = new AsyncMasterDelegateCommand(
            _ =>
            {
                executed = true;
                return Task.CompletedTask;
            },
            "test");

        Assert.That(command.Name, Is.EqualTo("test"));

        await command.Execute(null!);
        Assert.That(executed, Is.True);
    }
}
