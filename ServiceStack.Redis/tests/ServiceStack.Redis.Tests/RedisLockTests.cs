using System;
using System.Reflection;
using NUnit.Framework;

namespace ServiceStack.Redis.Tests;

[TestFixture]
public class RedisLockTests
{
    [TestCase(2500, 350, 350)]
    [TestCase(200, 350, 200)]
    [TestCase(2500, 0, 0)]
    [TestCase(2500, -5, 0)]
    [TestCase(2500, null, 2500)]
    public void Lock_retry_delay_respects_remaining_timeout(int backoffMs, int? remainingMs, int expectedMs)
    {
        var capRetryDelay = typeof(RedisLock).GetMethod("CapRetryDelay", BindingFlags.NonPublic | BindingFlags.Static);
        var remaining = remainingMs.HasValue ? TimeSpan.FromMilliseconds(remainingMs.Value) : (TimeSpan?)null;

        Assert.That(capRetryDelay.Invoke(null, new object[] { backoffMs, remaining }),
            Is.EqualTo(TimeSpan.FromMilliseconds(expectedMs)));
    }
}
