using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private sealed partial class ContainedOdbReader
    {
        private bool TryReadObject(string shaHex, int depth, out byte objType, out byte[] payload)
        {
            if (depth > MaxDeltaDepth) { objType = 0; payload = []; return false; }
            if (_objectCache.TryGetValue(shaHex, out var cached))
            {
                objType = cached.Type;
                payload = cached.Payload;
                return true;
            }

            var loosePath = Path.Combine(_objectsDir, shaHex[..2], shaHex[2..]);
            if (File.Exists(loosePath) && TryReadLooseObject(loosePath, out objType, out payload) &&
                MatchesObjectSha(shaHex, objType, payload))
            {
                CacheObjectBounded(shaHex, objType, payload);
                return true;
            }

            var targetBytes = Convert.FromHexString(shaHex);
            foreach (var (idx, fanout, count, pack) in _packs)
            {
                if (TryFindPackOffset(idx, fanout, count, targetBytes, out var offset) &&
                    TryReadPackObjectAtOffset(pack, offset, depth, out objType, out payload) &&
                    MatchesObjectSha(shaHex, objType, payload))
                {
                    CacheObjectBounded(shaHex, objType, payload);
                    return true;
                }
            }

            objType = 0;
            payload = [];
            return false;
        }

        private static bool MatchesObjectSha(string expectedShaHex, byte objType, byte[] payload)
        {
            var typeName = objType switch { 1 => "commit", 2 => "tree", 3 => "blob", 4 => "tag", _ => null };
            if (typeName is null || expectedShaHex.Length != 40) return false;
            using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            sha1.AppendData(Encoding.ASCII.GetBytes($"{typeName} {payload.Length}\0"));
            sha1.AppendData(payload);
            Span<byte> digest = stackalloc byte[20];
            return sha1.TryGetHashAndReset(digest, out _) &&
                   string.Equals(Convert.ToHexStringLower(digest), expectedShaHex, StringComparison.OrdinalIgnoreCase);
        }

        private void CacheObjectBounded(string shaHex, byte objType, byte[] payload)
        {
            if (payload.Length > MaxCacheableObjectBytes || _objectCache.ContainsKey(shaHex)) return;
            while (_objectCacheOrder.Count > 0 && _cachedObjectBytes + payload.Length > MaxObjectCacheBytes)
            {
                if (_objectCache.Remove(_objectCacheOrder.Dequeue(), out var evicted)) _cachedObjectBytes -= evicted.Payload.Length;
            }

            _objectCache[shaHex] = (objType, payload);
            _objectCacheOrder.Enqueue(shaHex);
            _cachedObjectBytes += payload.Length;
        }

        private bool TryReadLooseObject(string loosePath, out byte objType, out byte[] payload)
        {
            objType = 0;
            payload = [];
            if (!PathWhitelistGuard.IsAllowedContainedFilePath(loosePath, _allowedRoot, MaxObjectBytes)) return false;

            using var fs = new FileStream(loosePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(fs.SafeFileHandle, _allowedRoot) || fs.Length > MaxObjectBytes) return false;

            const int maxHeaderBytes = 64;
            var maxRawBytes = MaxObjectBytes + maxHeaderBytes;
            var totalRead = 0;
            using var zlib = new ZLibStream(fs, CompressionMode.Decompress);
            while (true)
            {
                if (totalRead == _looseBuffer.Length)
                {
                    if (_looseBuffer.Length >= maxRawBytes + 1) return false;
                    Array.Resize(ref _looseBuffer, Math.Min(maxRawBytes + 1, _looseBuffer.Length * 2));
                }

                var read = zlib.Read(_looseBuffer, totalRead, _looseBuffer.Length - totalRead);
                if (read == 0) break;
                totalRead += read;
            }

            if (totalRead > maxRawBytes) return false;
            var nulIdx = Array.IndexOf(_looseBuffer, (byte)0, 0, Math.Min(totalRead, maxHeaderBytes));
            if (nulIdx <= 0) return false;

            var header = Encoding.ASCII.GetString(_looseBuffer, 0, nulIdx);
            var spaceIdx = header.IndexOf(' ', StringComparison.Ordinal);
            if (spaceIdx <= 0 || !int.TryParse(header[(spaceIdx + 1)..], out var bodyLen) ||
                bodyLen < 0 || bodyLen > MaxObjectBytes || totalRead - nulIdx - 1 != bodyLen)
            {
                return false;
            }

            objType = header[..spaceIdx] switch { "commit" => 1, "tag" => 4, _ => 0 };
            if (objType == 0) return false;
            payload = _looseBuffer.AsSpan(nulIdx + 1, bodyLen).ToArray();
            return true;
        }
    }
}
