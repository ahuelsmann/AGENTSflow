using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private sealed partial class ContainedOdbReader
    {
        private bool TryReadPackObjectAtOffset(FileStream pack, long entryOffset, int depth, out byte objType, out byte[] payload)
        {
            objType = 0;
            payload = [];
            if (depth > MaxDeltaDepth || entryOffset < 12 || entryOffset >= pack.Length)
            {
                return false;
            }

            pack.Position = entryOffset;
            var b = pack.ReadByte();
            if (b < 0)
            {
                return false;
            }

            var rawType = (byte)((b >> 4) & 0x07);
            if (rawType is not (1 or 4 or 6 or 7))
            {
                return false;
            }

            long size = b & 0x0F;
            var shift = 4;
            while ((b & 0x80) != 0)
            {
                b = pack.ReadByte();
                if (b < 0 || shift > 28)
                {
                    return false;
                }

                size |= (long)(b & 0x7F) << shift;
                shift += 7;
            }

            if (size < 0 || size > MaxObjectBytes)
            {
                return false;
            }

            long ofsBaseOffset = -1;
            string? refBaseHex = null;
            if (rawType == 6)
            {
                b = pack.ReadByte();
                if (b < 0)
                {
                    return false;
                }

                long rel = b & 0x7F;
                while ((b & 0x80) != 0)
                {
                    b = pack.ReadByte();
                    if (b < 0)
                    {
                        return false;
                    }

                    rel = ((rel + 1) << 7) | (long)(b & 0x7F);
                }

                ofsBaseOffset = entryOffset - rel;
            }
            else if (rawType == 7)
            {
                Span<byte> baseSha = stackalloc byte[20];
                pack.ReadExactly(baseSha);
                refBaseHex = Convert.ToHexStringLower(baseSha);
            }

            var data = new byte[size];
            using (var zlib = new ZLibStream(pack, CompressionMode.Decompress, leaveOpen: true))
            {
                zlib.ReadExactly(data);
            }

            if (rawType is 1 or 4)
            {
                objType = rawType;
                payload = data;
                return true;
            }

            byte[] basePayload;
            if (rawType == 6)
            {
                if (!TryReadPackObjectAtOffset(pack, ofsBaseOffset, depth + 1, out objType, out basePayload))
                {
                    return false;
                }
            }
            else if (refBaseHex is null || !TryReadObject(refBaseHex, depth + 1, out objType, out basePayload))
            {
                return false;
            }

            return TryApplyGitDelta(basePayload, data, out payload);
        }

        private static bool TryApplyGitDelta(byte[] baseBuf, byte[] delta, out byte[] result)
        {
            result = [];
            var pos = 0;
            if (!TryReadDeltaVarint(delta, ref pos, out var srcLen) || srcLen != baseBuf.Length ||
                !TryReadDeltaVarint(delta, ref pos, out var tgtLen) || tgtLen > MaxObjectBytes)
            {
                return false;
            }

            var output = new byte[tgtLen];
            var outPos = 0;
            while (pos < delta.Length)
            {
                var cmd = delta[pos++];
                if ((cmd & 0x80) != 0)
                {
                    int cpOff = 0, cpSize = 0;
                    for (var s = 0; s < 4; s++)
                    {
                        if ((cmd & (1 << s)) != 0)
                        {
                            if (pos >= delta.Length) return false;
                            cpOff |= delta[pos++] << (s * 8);
                        }
                    }

                    for (var s = 0; s < 3; s++)
                    {
                        if ((cmd & (1 << (s + 4))) != 0)
                        {
                            if (pos >= delta.Length) return false;
                            cpSize |= delta[pos++] << (s * 8);
                        }
                    }

                    if (cpSize == 0) cpSize = 0x10000;
                    if (cpOff < 0 || cpSize < 0 || cpOff + cpSize > baseBuf.Length || outPos + cpSize > output.Length)
                    {
                        return false;
                    }

                    Buffer.BlockCopy(baseBuf, cpOff, output, outPos, cpSize);
                    outPos += cpSize;
                }
                else if (cmd > 0)
                {
                    if (pos + cmd > delta.Length || outPos + cmd > output.Length) return false;
                    Buffer.BlockCopy(delta, pos, output, outPos, cmd);
                    pos += cmd;
                    outPos += cmd;
                }
                else
                {
                    return false;
                }
            }

            if (outPos != tgtLen)
            {
                return false;
            }

            result = output;
            return true;
        }

        private static bool TryReadDeltaVarint(byte[] buf, ref int pos, out int value)
        {
            value = 0;
            var shift = 0;
            while (pos < buf.Length && shift <= 28)
            {
                var b = buf[pos++];
                value |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                {
                    return true;
                }

                shift += 7;
            }

            return false;
        }

        private static bool TryFindPackOffset(FileStream idx, uint[] fanout, uint count, ReadOnlySpan<byte> sha20, out long packOffset)
        {
            packOffset = -1;
            var firstByte = sha20[0];
            var lo = firstByte == 0 ? 0 : (int)fanout[firstByte - 1];
            var hi = (int)fanout[firstByte] - 1;
            Span<byte> candidate = stackalloc byte[20];
            while (lo <= hi)
            {
                var mid = lo + ((hi - lo) / 2);
                idx.Position = 8 + 1024 + (long)mid * 20;
                idx.ReadExactly(candidate);
                var cmp = sha20.SequenceCompareTo(candidate);
                if (cmp == 0)
                {
                    idx.Position = 8 + 1024 + (long)count * 24 + (long)mid * 4;
                    Span<byte> rawOff = stackalloc byte[4];
                    idx.ReadExactly(rawOff);
                    var off32 = BinaryPrimitives.ReadUInt32BigEndian(rawOff);
                    if ((off32 & 0x8000_0000) == 0)
                    {
                        packOffset = off32;
                        return true;
                    }

                    var largeIdx = off32 & 0x7FFF_FFFF;
                    idx.Position = 8 + 1024 + (long)count * 28 + (long)largeIdx * 8;
                    Span<byte> raw64 = stackalloc byte[8];
                    idx.ReadExactly(raw64);
                    packOffset = checked((long)BinaryPrimitives.ReadUInt64BigEndian(raw64));
                    return true;
                }

                if (cmp < 0) hi = mid - 1;
                else lo = mid + 1;
            }

            return false;
        }

        private void EnsurePacksLoaded()
        {
            if (_packsLoaded)
            {
                return;
            }

            _packsLoaded = true;
            var packDir = Path.Combine(_objectsDir, "pack");
            if (!Directory.Exists(packDir) || !PathWhitelistGuard.IsAllowedContainedDirectoryPath(packDir, _allowedRoot))
            {
                return;
            }

            Span<byte> idxHeader = stackalloc byte[8];
            Span<byte> packHeader = stackalloc byte[12];
            var fBuf = new byte[256 * 4];
            foreach (var idxPath in Directory.EnumerateFiles(packDir, "pack-*.idx"))
            {
                var packPath = Path.ChangeExtension(idxPath, ".pack");
                if (!File.Exists(packPath) ||
                    !PathWhitelistGuard.IsAllowedContainedFilePath(idxPath, _allowedRoot, 256L * 1024 * 1024) ||
                    !PathWhitelistGuard.IsAllowedContainedFilePath(packPath, _allowedRoot, 2048L * 1024 * 1024))
                {
                    continue;
                }

                var transferred = false;
                FileStream? idxFs = null;
                FileStream? packFs = null;
                try
                {
                    idxFs = new FileStream(idxPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    packFs = new FileStream(packPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (!PathWhitelistGuard.IsOpenedFileHandleContained(idxFs.SafeFileHandle, _allowedRoot) ||
                        !PathWhitelistGuard.IsOpenedFileHandleContained(packFs.SafeFileHandle, _allowedRoot))
                    {
                        throw new IOException("Pack handle failed containment check.");
                    }

                    idxFs.ReadExactly(idxHeader);
                    packFs.ReadExactly(packHeader);
                    var idxMagicOk = idxHeader[0] == 0xFF && idxHeader[1] == (byte)'t' && idxHeader[2] == (byte)'O' && idxHeader[3] == (byte)'c' &&
                        BinaryPrimitives.ReadUInt32BigEndian(idxHeader[4..]) == 2;
                    var packMagicOk = packHeader[0] == (byte)'P' && packHeader[1] == (byte)'A' && packHeader[2] == (byte)'C' && packHeader[3] == (byte)'K' &&
                        BinaryPrimitives.ReadUInt32BigEndian(packHeader[4..8]) == 2;
                    if (!idxMagicOk || !packMagicOk)
                    {
                        continue;
                    }

                    var fanout = new uint[256];
                    idxFs.ReadExactly(fBuf);
                    for (var i = 0; i < 256; i++)
                    {
                        fanout[i] = BinaryPrimitives.ReadUInt32BigEndian(fBuf.AsSpan(i * 4, 4));
                    }

                    _packs.Add((idxFs, fanout, fanout[255], packFs));
                    transferred = true;
                }
                finally
                {
                    if (!transferred)
                    {
                        packFs?.Dispose();
                        idxFs?.Dispose();
                    }
                }
            }
        }

        private bool TryPeelAndExportToCommit(string oid, string destObjectsDir, out string commitSha)
        {
            commitSha = oid;
            var current = oid;
            for (var hop = 0; hop <= 8; hop++)
            {
                if (!TryReadObject(current, 0, out var objType, out var payload))
                {
                    return false;
                }

                if (objType == 1)
                {
                    commitSha = current;
                    return true;
                }

                if (objType != 4)
                {
                    return false;
                }

                WriteLooseObject(destObjectsDir, current, objType, payload);
                string? target = null;
                foreach (var line in Encoding.UTF8.GetString(payload).Split('\n'))
                {
                    if (line.Length == 0) break;
                    if (line.StartsWith("object ", StringComparison.Ordinal))
                    {
                        target = line["object ".Length..].Trim();
                        break;
                    }
                }

                if (target is not { Length: 40 } || !IsHexString(target))
                {
                    return false;
                }

                current = target;
            }

            return false;
        }

        private static (List<string> Parents, long CommitterTimeSeconds) ParseCommitHeader(byte[] payload)
        {
            var parents = new List<string>(2);
            long committerTime = 0;
            foreach (var line in Encoding.UTF8.GetString(payload).Split('\n'))
            {
                if (line.Length == 0)
                {
                    break;
                }

                if (line.StartsWith("parent ", StringComparison.Ordinal))
                {
                    var pSha = line["parent ".Length..].Trim();
                    if (pSha.Length == 40 && IsHexString(pSha))
                    {
                        parents.Add(pSha);
                    }
                }
                else if (line.StartsWith("committer ", StringComparison.Ordinal))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && long.TryParse(parts[^2], out var ts))
                    {
                        committerTime = ts;
                    }
                }
            }

            return (parents, committerTime);
        }

        private static void WriteLooseObject(string destObjectsDir, string shaHex, byte objType, byte[] payload)
        {
            var subDir = Path.Combine(destObjectsDir, shaHex[..2]);
            Directory.CreateDirectory(subDir);
            var outPath = Path.Combine(subDir, shaHex[2..]);
            if (File.Exists(outPath))
            {
                return;
            }

            var typeName = objType == 4 ? "tag" : "commit";
            var headerBytes = Encoding.ASCII.GetBytes($"{typeName} {payload.Length}\0");
            using var fs = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var zlib = new ZLibStream(fs, CompressionLevel.Fastest);
            zlib.Write(headerBytes);
            zlib.Write(payload);
        }

        private static bool IsHexString(string text)
        {
            foreach (var ch in text)
            {
                if (!Uri.IsHexDigit(ch))
                {
                    return false;
                }
            }

            return true;
        }

        public void Dispose()
        {
            foreach (var (idx, _, _, pack) in _packs)
            {
                idx.Dispose();
                pack.Dispose();
            }

            _packs.Clear();
        }
    }
}
