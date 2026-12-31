using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ServiceStack.Redis.Tests;

/// <summary>
/// new RedisClient(Uri) must use TLS whenever the same connection string would. Doesn't need redis-server.
/// </summary>
[TestFixture]
public class RedisClientUriTests
{
    [Test]
    public void Rediss_Uri_uses_same_config_as_connection_string()
    {
        const string url = "rediss://user:p%40ss@remote-host:6390/2?Client=app";
        using var redis = new RedisClient(new Uri(url));
        using var expected = new RedisClient(url);

        Assert.That(redis.Ssl, Is.True);
        Assert.That(redis.Host, Is.EqualTo("remote-host"));
        Assert.That(redis.Port, Is.EqualTo(6390));
        Assert.That(redis.Username, Is.EqualTo("user"));
        Assert.That(redis.Password, Is.EqualTo("p@ss"));
        Assert.That(redis.Db, Is.EqualTo(2));
        Assert.That(redis.Client, Is.EqualTo("app"));
        Assert.That(expected.Ssl, Is.True);
        Assert.That(redis.Username, Is.EqualTo(expected.Username));
        Assert.That(redis.Password, Is.EqualTo(expected.Password));
    }

    [TestCase("rediss://remote-host", true, 6380)]
    [TestCase("REDISS://remote-host", true, 6380)]
    [TestCase("redis://remote-host?ssl=true", true, 6380)]
    [TestCase("redis://:secret@remote-host:6390?db=1&SSL=True", true, 6390)]
    [TestCase("redis://remote-host:6379?ssl=false", false, 6379)]
    [TestCase("redis://remote-host", false, 6379)]
    public void Uri_uses_TLS_and_default_port(string url, bool ssl, int port)
    {
        using var redis = new RedisClient(new Uri(url));
        Assert.That(redis.Ssl, Is.EqualTo(ssl));
        Assert.That(redis.Port, Is.EqualTo(port));
    }

    [Test]
    public void Redis_Uri_uses_SslProtocols()
    {
        using var redis = new RedisClient(new Uri("redis://remote-host?ssl=true&sslprotocols=Tls12"));
        Assert.That(redis.SslProtocols, Is.EqualTo(System.Security.Authentication.SslProtocols.Tls12));
    }

    [TestCase("redis://remote-host:6379", null)]
    [TestCase("redis://secret@remote-host:6379", "secret")]
    [TestCase("redis://user:secret@remote-host:6379/1", "secret")]
    [TestCase("tcp://remote-host:6379", null)]
    public void Other_Uris_are_unchanged(string url, string password)
    {
        using var redis = new RedisClient(new Uri(url));
        Assert.That(redis.Ssl, Is.False);
        Assert.That(redis.Host, Is.EqualTo("remote-host"));
        Assert.That(redis.Port, Is.EqualTo(6379));
        Assert.That(redis.Username, Is.Null);
        Assert.That(redis.Client, Is.Null);
        Assert.That(redis.Password, Is.EqualTo(password));
        Assert.That(redis.Db, Is.EqualTo(0));
    }

    [TestCase("rediss://:secret@127.0.0.1:{0}")]
    [TestCase("redis://:secret@127.0.0.1:{0}?ssl=true")]
    public async Task Uri_does_not_send_password_in_plain_text(string url)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var connect = Task.Run(() =>
            {
                using var redis = new RedisClient(new Uri(string.Format(url, port))) { RetryTimeout = 1 };
                try { redis.Ping(); } catch { /* the listener closes the connection */ }
            });
            var bytes = new byte[1];
            using (var socket = await listener.AcceptTcpClientAsync())
                Assert.That(await socket.GetStream().ReadAsync(bytes, 0, 1), Is.EqualTo(1));
            listener.Stop();
            Assert.That(bytes[0], Is.EqualTo(0x16), "Should start with a TLS handshake");
            await connect;
        }
        finally
        {
            listener.Stop();
        }
    }
}
