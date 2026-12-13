using System;
using System.Collections.Generic;
using System.IO;
using CGSSViewer.Generated;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Two-tier cache for unwrapped, retargeted UnityFS bundles:
    ///   1. In-memory LRU bounded by <see cref="CgssCacheConfig.MemoryLruEntries"/>.
    ///   2. Disk cache under <see cref="CgssCacheConfig.DiskCacheSubdir"/> keyed by
    ///      <c>&lt;hash&gt;_v&lt;PipelineVersion&gt;.bin</c>, bounded by <see cref="CgssCacheConfig.DiskCacheMaxMb"/>.
    /// </summary>
    public sealed class BundleDiskCache
    {
        readonly string _dir;
        readonly long _maxBytes;
        readonly int _lruCap;
        readonly Dictionary<string, LinkedListNode<(string key, byte[] data)>> _lruMap =
            new Dictionary<string, LinkedListNode<(string, byte[])>>(StringComparer.Ordinal);
        readonly LinkedList<(string key, byte[] data)> _lruList =
            new LinkedList<(string, byte[])>();
        readonly object _gate = new object();

        public BundleDiskCache(string rootDir)
        {
            _dir = Path.Combine(rootDir, CgssCacheConfig.DiskCacheSubdir);
            _maxBytes = (long)CgssCacheConfig.DiskCacheMaxMb * 1024L * 1024L;
            _lruCap = Math.Max(4, CgssCacheConfig.MemoryLruEntries);
        }

        public static string KeyOf(string hash) =>
            $"{hash}_v{CgssCacheConfig.PipelineVersion}r";

        public bool TryGet(string hash, out byte[] data)
        {
            if (string.IsNullOrEmpty(hash)) { data = null; return false; }
            string key = KeyOf(hash);

            lock (_gate)
            {
                if (_lruMap.TryGetValue(key, out var node))
                {
                    _lruList.Remove(node);
                    _lruList.AddFirst(node);
                    data = node.Value.data;
                    return true;
                }
            }

            string path = Path.Combine(_dir, key + ".bin");
            if (!File.Exists(path)) { data = null; return false; }
            try
            {
                data = File.ReadAllBytes(path);
                File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
                PutMemory(key, data);
                return true;
            }
            catch
            {
                data = null;
                return false;
            }
        }

        public void Put(string hash, byte[] data)
        {
            if (string.IsNullOrEmpty(hash) || data == null || data.Length == 0) return;
            string key = KeyOf(hash);
            PutMemory(key, data);

            try
            {
                Directory.CreateDirectory(_dir);
                string path = Path.Combine(_dir, key + ".bin");
                if (!File.Exists(path))
                {
                    File.WriteAllBytes(path, data);
                    EvictDiskIfNeeded();
                }
            }
            catch
            {
                // Disk cache is best-effort; memory LRU still holds the entry.
            }
        }

        void PutMemory(string key, byte[] data)
        {
            lock (_gate)
            {
                if (_lruMap.TryGetValue(key, out var existing))
                {
                    _lruList.Remove(existing);
                    _lruMap.Remove(key);
                }
                var node = new LinkedListNode<(string, byte[])>((key, data));
                _lruList.AddFirst(node);
                _lruMap[key] = node;
                while (_lruList.Count > _lruCap)
                {
                    var last = _lruList.Last;
                    _lruList.RemoveLast();
                    _lruMap.Remove(last.Value.key);
                }
            }
        }

        void EvictDiskIfNeeded()
        {
            var files = new DirectoryInfo(_dir).GetFiles("*.bin");
            long total = 0;
            foreach (var f in files) total += f.Length;
            if (total <= _maxBytes) return;

            Array.Sort(files, (a, b) => a.LastAccessTimeUtc.CompareTo(b.LastAccessTimeUtc));
            foreach (var f in files)
            {
                if (total <= _maxBytes) break;
                long len = f.Length;
                try { f.Delete(); total -= len; } catch { }
            }
        }
    }
}
