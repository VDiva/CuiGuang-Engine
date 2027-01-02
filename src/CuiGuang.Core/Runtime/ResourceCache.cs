using System.Diagnostics;
using System.Text.Json;
using CuiGuang.Core;
using Entry = CuiGuang.Runtime.AssetIndex.Entry;

namespace CuiGuang.Runtime;

public static partial class Resources
{
    readonly record struct Payload(object Value, long Bytes)
    {
        public static Payload Decode(Entry entry)
        {
            if (entry.ScriptType != null)
            {
                var bytes = GameFiles.ReadAllBytes(entry.FullName);
                return new(JsonSerializer.Deserialize<JsonElement>(bytes), bytes.LongLength);
            }
            var value = entry.Read(entry.Kind);
            long length = value switch
            {
                byte[] raw => raw.LongLength,
                string text => (long)text.Length * sizeof(char),
                _ => GameFiles.Length(entry.FullName)
            };
            return new(value,length);
        }
    }

    // Keep queue ownership on the completion source. No closure is needed for
    // a deferred initialization, and cancellation can unlink a single item.
    abstract class Work() : TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously)
    {
        public LinkedListNode<Work>? Position;
        public long Sequence;
    }

    sealed class Pending(Entry entry, Type expected) : Work
    {
        public readonly Entry Entry = entry;
        public readonly Type Expected = expected;
        // A synchronous request can join the I/O directly, even if Step has not
        // yet pumped the async request's script initialization.
        public readonly Lazy<Payload> Input = new(() => Payload.Decode(entry));
        public bool Initializing;
        public DataAsset? Provisional;
    }

    sealed class Catalog(AssetIndex index)
    {
        sealed class Notification(Catalog owner, Action callback) : Work
        {
            public CancellationTokenRegistration Registration;
            public void Cancel(CancellationToken token)
            {
                lock (owner.gate) owner.Unqueue(this);
                TrySetCanceled(token);
            }

            public void Invoke()
            {
                try
                {
                    var token = Registration.Token;
                    if (token.IsCancellationRequested) { TrySetCanceled(token); return; }
                    callback();
                    TrySetResult(null);
                }
                catch (Exception error) { TrySetException(error); }
                finally { Registration.Unregister(); }
            }
        }

        sealed record Cached(object Value, long Bytes, LinkedListNode<Entry> Position);
        public readonly AssetIndex Index = index;
        readonly object gate = new();
        readonly Dictionary<Entry,Cached> cache = [];
        readonly LinkedList<Entry> recency = new();
        readonly Dictionary<Entry,Pending> pending = [];
        readonly LinkedList<Work> callbacks = new();
        long sequence;
        readonly SemaphoreSlim readers = new(4);
        long bytes, budget = long.MaxValue, epoch;
        int owner = Environment.CurrentManagedThreadId;

        public long Bytes { get { lock (gate) return bytes; } }
        public int Count { get { lock (gate) return cache.Count; } }
        public int Backlog { get { lock (gate) return callbacks.Count; } }
        public int CallbackLimit;
        public double TimeLimitMs;
        public double LongestCallbackMs;
        public long Epoch { get { lock (gate) return epoch; } }
        public long Budget
        {
            get { lock (gate) return budget; }
            set { lock (gate) { budget = value; Trim(0); } }
        }

        void Evict(Entry entry)
        {
            var item = cache[entry];
            bytes -= item.Bytes;
            recency.Remove(item.Position);
            cache.Remove(entry);
        }

        void Trim(long reserve)
        {
            while ((budget == 0 || bytes > budget - reserve) && recency.First != null)
                Evict(recency.First.Value);
        }

        // Queue mutations and pending request ownership share the same lock.
        void Enqueue(Work item)
        {
            item.Sequence = ++sequence;
            item.Position = callbacks.AddLast(item);
        }

        void Unqueue(Work item)
        {
            if (item.Position is not {} node) return;
            callbacks.Remove(node);
            item.Position = null;
        }

        public bool Remove(Entry entry)
        {
            lock (gate)
            {
                if (cache.ContainsKey(entry)) Evict(entry);
                else if (pending.Remove(entry,out var request))
                {
                    Unqueue(request);
                    request.TrySetCanceled();
                }
                else return false;
                Interlocked.Increment(ref version);
                return true;
            }
        }

        public bool RemoveInstance(object value)
        {
            lock (gate)
            {
                foreach (var (entry,item) in cache)
                    if (ReferenceEquals(item.Value,value)) return Remove(entry);
                return false;
            }
        }

        public void Invalidate(bool scriptsOnly)
        {
            lock (gate)
            {
                epoch++;
                foreach (var request in pending.Values) request.TrySetCanceled();
                pending.Clear();
                while (callbacks.First is {} node)
                {
                    Unqueue(node.Value);
                    if (node.Value is Notification item)
                    {
                        // Never wait on a cancellation callback while holding gate.
                        item.Registration.Unregister();
                        item.TrySetCanceled();
                    }
                }
                if (scriptsOnly)
                {
                    foreach (var entry in cache.Keys.Where(e => e.ScriptType != null).ToArray()) Evict(entry);
                }
                else
                {
                    cache.Clear();
                    recency.Clear();
                    bytes = 0;
                }
                Interlocked.Increment(ref version);
            }
        }

        public ValueTask<object?> Read(Entry entry, Type expected, bool background)
        {
            Pending request;
            bool start;
            lock (gate)
            {
                if (Current != this) throw new OperationCanceledException();
                if (cache.TryGetValue(entry,out var item))
                {
                    recency.Remove(item.Position);
                    recency.AddLast(item.Position);
                    return ValueTask.FromResult<object?>(item.Value);
                }
                if (!background && entry.ScriptType != null && owner != Environment.CurrentManagedThreadId)
                    throw new InvalidOperationException("请在游戏线程加载脚本数据，或使用 Resources.LoadAsync。");
                start = !pending.TryGetValue(entry,out request!);
                if (start) pending.Add(entry, request = new(entry,expected));
                else if (!background && request.Provisional is {} partial)
                    return ValueTask.FromResult<object?>(partial);
            }
            if (!background) Decode(request,false);
            else if (start) _ = ReadWorker(request);
            return new(request.Task);
        }

        async Task ReadWorker(Pending request)
        {
            await readers.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!request.Task.IsCompleted)
                    await Task.Run(() => Decode(request,true)).ConfigureAwait(false);
            }
            finally { readers.Release(); }
        }

        bool Active(Pending request) => Current == this && pending.GetValueOrDefault(request.Entry) == request;

        void Decode(Pending request, bool background)
        {
            try
            {
                var input = request.Input.Value;
                var entry = request.Entry;
                object? value = input.Value;
                if (entry.ScriptType != null)
                {
                    lock (gate)
                    {
                        if (!Active(request)) return;
                        if (background)
                        {
                            if (!request.Initializing) Enqueue(request);
                            return;
                        }
                        // A synchronous join can win immediately before or
                        // after the worker queued the initialization.
                        request.Initializing = true;
                        Unqueue(request);
                    }
                    value = Asset(this,entry,request.Expected,(JsonElement)value,request);
                }

                lock (gate)
                {
                    if (!Active(request)) return;
                    pending.Remove(entry);
                    if (value != null && budget > 0 && input.Bytes <= budget)
                    {
                        Trim(input.Bytes);
                        cache.Add(entry,new(value,input.Bytes,recency.AddLast(entry)));
                        bytes += input.Bytes;
                    }
                    request.TrySetResult(value);
                }
            }
            catch (Exception error)
            {
                lock (gate)
                {
                    if (!Active(request)) return;
                    pending.Remove(request.Entry);
                    request.TrySetException(error);
                }
            }
        }

        public Task Dispatch(long generation, Action callback, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (Current != this || generation != epoch) throw new OperationCanceledException();
                var item = new Notification(this,callback);
                Enqueue(item);
                if (token.CanBeCanceled)
                    item.Registration = token.UnsafeRegister(static (state,canceled) => ((Notification)state!).Cancel(canceled),item);
                return item.Task;
            }
        }

        public void Pump()
        {
            int count;
            long lastQueued;
            lock (gate)
            {
                owner = Environment.CurrentManagedThreadId;
                count = callbacks.Count;
                lastQueued = sequence;
            }
            int limit=Volatile.Read(ref CallbackLimit);
            if (limit>0) count=Math.Min(count,limit);
            LongestCallbackMs=0;
            if (count==0) return;
            double ms=Volatile.Read(ref TimeLimitMs);
            long start=Stopwatch.GetTimestamp(), last=start;
            // Call code outside the cache lock. Callbacks can load more assets,
            // clear the cache, or end the session.
            while (count-- > 0)
            {
                Work item;
                lock (gate)
                {
                    // A callback removed during this pump must not let newly
                    // enqueued work slip into the current frame's snapshot.
                    if (Current != this || callbacks.First is not {} node || node.Value.Sequence > lastQueued) return;
                    item = node.Value;
                    Unqueue(item);
                }
                if (item is Pending request) Decode(request,false);
                else ((Notification)item).Invoke();
                long now=Stopwatch.GetTimestamp();
                LongestCallbackMs=Math.Max(LongestCallbackMs,Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);
                if (ms>0 && Stopwatch.GetElapsedTime(start,now).TotalMilliseconds>=ms) break;
                last=now;
            }
        }
    }
}
