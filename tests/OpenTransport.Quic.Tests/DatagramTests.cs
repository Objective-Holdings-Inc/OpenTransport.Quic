using System.Threading.Tasks;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Design lock D4. Datagrams return in slice D1 on top of the lifted types. The Q1 spike's tests with these names,
/// and the code they exercise, are in <c>spike/q1-datagram</c> until then; these entries keep the pending work visible.
/// </summary>
public sealed class DatagramTests
{
    private const string PENDING = "slice D1";

    [Test]
    [Skip(PENDING)]
    public Task DatagramRoundTrip() => Task.CompletedTask;

    [Test]
    [Skip(PENDING)]
    public Task ManyDatagramsAreDelivered() => Task.CompletedTask;

    [Test]
    [Skip(PENDING)]
    public Task OversizeDatagramIsRefused() => Task.CompletedTask;

    [Test]
    [Skip(PENDING)]
    public Task SendIsRefusedWhenThePeerDisabledDatagrams() => Task.CompletedTask;

    [Test]
    [Skip(PENDING)]
    public Task StreamAndDatagramsShareAConnection() => Task.CompletedTask;
}
