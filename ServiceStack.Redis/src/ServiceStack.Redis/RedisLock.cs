using ServiceStack.Text;
using System;
using System.Diagnostics;

namespace ServiceStack.Redis;

public partial class RedisLock
    : IDisposable
{
    private readonly object untypedClient;
    private readonly string key;
    private string lockValue;

    private RedisLock(object redisClient, string key)
    {
        this.untypedClient = redisClient;
        this.key = key;
    }

    public RedisLock(IRedisClient redisClient, string key, TimeSpan? timeOut)
        : this(redisClient, key)
    {
        RetryUntilTrue(
            () =>
            {
                //This pattern is taken from the redis command for SETNX http://redis.io/commands/setnx

                //Calculate a unix time for when the lock should expire
                var realSpan = timeOut ?? new TimeSpan(365, 0, 0, 0); //if nothing is passed in the timeout hold for a year
                var expireTime = DateTime.UtcNow.Add(realSpan);
                var lockString = (expireTime.ToUnixTimeMs() + 1).ToString();

                //Try to set the lock, if it does not exist this will succeed and the lock is obtained
                var nx = redisClient.SetValueIfNotExists(key, lockString);
                if (nx)
                {
                    this.lockValue = lockString;
                    return true;
                }

                //If we've gotten here then a key for the lock is present. This could be because the lock is
                //correctly acquired or it could be because a client that had acquired the lock crashed (or didn't release it properly).
                //Therefore we need to get the value of the lock to see when it should expire

                redisClient.Watch(key);
                var lockExpireString = redisClient.Get<string>(key);
                if (!long.TryParse(lockExpireString, out var lockExpireTime))
                {
                    redisClient.UnWatch();  // since the client is scoped externally
                    return false;
                }

                //If the expire time is greater than the current time then we can't let the lock go yet
                if (lockExpireTime > DateTime.UtcNow.ToUnixTimeMs())
                {
                    redisClient.UnWatch();  // since the client is scoped externally
                    return false;
                }

                //If the expire time is less than the current time then it wasn't released properly and we can attempt to 
                //acquire the lock. The above call to Watch(_lockKey) enrolled the key in monitoring, so if it changes
                //before we call Commit() below, the Commit will fail and return false, which means that another thread 
                //was able to acquire the lock before we finished processing.
                using var trans = redisClient.CreateTransaction();
                trans.QueueCommand(r => r.Set(key, lockString));
                var success = trans.Commit(); //returns false if Transaction failed
                if (success)
                    this.lockValue = lockString;
                return success;
            },
            timeOut
        );
    }

    private static void RetryUntilTrue(Func<bool> action, TimeSpan? timeOut)
    {
        var elapsed = Stopwatch.StartNew();
        var attempt = 0;

        while (timeOut == null || elapsed.Elapsed < timeOut.Value)
        {
            if (action())
                return;

            var backoff = ExecUtils.CalculateFullJitterBackOffDelay(++attempt);
            var delay = CapRetryDelay(backoff, timeOut - elapsed.Elapsed);
            if (delay > TimeSpan.Zero)
                TaskUtils.Sleep(delay);
        }

        throw new TimeoutException($"Exceeded timeout of {timeOut.Value}");
    }

    private static TimeSpan CapRetryDelay(int backoffMs, TimeSpan? remaining)
    {
        var delay = TimeSpan.FromMilliseconds(backoffMs);
        if (remaining is not { } budget || delay <= budget)
            return delay;

        return budget > TimeSpan.Zero ? budget : TimeSpan.Zero;
    }

    public void Dispose()
    {
        var client = untypedClient as IRedisClient;
        if (client == null || lockValue == null)
            return;

        try
        {
            client.Watch(key);
            var currentVal = client.Get<string>(key);
            if (currentVal == lockValue)
            {
                using var trans = client.CreateTransaction();
                trans.QueueCommand(r => r.Remove(key));
                trans.Commit();
            }
            else
            {
                client.UnWatch();
            }
        }
        catch
        {
            // Failure during lock cleanup shouldn't crash callers
        }
    }
}
