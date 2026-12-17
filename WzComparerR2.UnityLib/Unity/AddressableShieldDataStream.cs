using System;
using System.Security.Cryptography;

namespace WzComparerR2.UnityLib.Unity
{
    internal sealed class AddressableShieldDataStream : IUnityDataStream
    {
        private const int PrefixSize = 12;
        private const int MaxHeaderSize = 4096;
        private const int KeySize = 32;
        private const int IvSize = 16;
        private const int HashSize = 32;

        private readonly IUnityDataStream source;
        private readonly byte[] header;
        private readonly long bodyOffset;

        private AddressableShieldDataStream(IUnityDataStream source, byte[] prefix)
        {
            int plainLength = ReadInt32(prefix, 4);
            int cipherLength = ReadInt32(prefix, 8);
            if (plainLength < 0 || plainLength > MaxHeaderSize || cipherLength != (plainLength / IvSize + 1) * IvSize)
            {
                throw new UnityException("Addressable Shield 헤더 길이가 유효하지 않습니다.");
            }

            int hashOffset = PrefixSize + cipherLength + KeySize + IvSize;
            this.bodyOffset = hashOffset + HashSize;
            if (source.Length < this.bodyOffset)
            {
                throw new UnityException("Addressable Shield 메타데이터가 잘렸습니다.");
            }

            byte[] metadata = new byte[(int)this.bodyOffset];
            source.ReadAt(0, metadata, 0, metadata.Length);
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(metadata, 0, hashOffset);
                int difference = 0;
                for (int i = 0; i < HashSize; i++)
                {
                    difference |= hash[i] ^ metadata[hashOffset + i];
                }
                if (difference != 0)
                {
                    throw new UnityException("Addressable Shield SHA-256 검증에 실패했습니다.");
                }
            }

            byte[] key = new byte[KeySize];
            byte[] iv = new byte[IvSize];
            Buffer.BlockCopy(metadata, PrefixSize + cipherLength, key, 0, key.Length);
            Buffer.BlockCopy(metadata, PrefixSize + cipherLength + KeySize, iv, 0, iv.Length);
            try
            {
                using (Aes aes = Aes.Create())
                {
                    aes.KeySize = KeySize * 8;
                    aes.BlockSize = IvSize * 8;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    using (ICryptoTransform decryptor = aes.CreateDecryptor(key, iv))
                    {
                        this.header = decryptor.TransformFinalBlock(metadata, PrefixSize, cipherLength);
                    }
                }
            }
            catch (CryptographicException ex)
            {
                throw new UnityException("Addressable Shield 헤더 복호화에 실패했습니다.", ex);
            }
            if (this.header.Length != plainLength)
            {
                throw new UnityException("Addressable Shield 복호화된 헤더 길이가 일치하지 않습니다.");
            }
            this.source = source;
        }

        internal static IUnityDataStream WrapIfEncrypted(IUnityDataStream source)
        {
            if (source.Length < 4)
            {
                return source;
            }
            byte[] prefix = new byte[PrefixSize];
            source.ReadAt(0, prefix, 0, 4);
            if (prefix[0] != 0xA4 || prefix[1] != 0xAC || prefix[2] != 0xEF || prefix[3] != 0x29)
            {
                return source;
            }
            if (source.Length < PrefixSize)
            {
                throw new UnityException("Addressable Shield Prefix가 잘렸습니다.");
            }
            source.ReadAt(4, prefix, 4, PrefixSize - 4);
            return new AddressableShieldDataStream(source, prefix);
        }

        public long Length
        {
            get { return this.header.Length + this.source.Length - this.bodyOffset; }
        }

        public void ReadAt(long offset, byte[] buffer, int bufferOffset, int count)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }
            if (bufferOffset < 0 || count < 0 || bufferOffset > buffer.Length - count)
            {
                throw new ArgumentOutOfRangeException(nameof(bufferOffset));
            }
            if (offset < 0 || offset > this.Length - count)
            {
                throw new UnityException("Addressable Shield 스트림 읽기 범위를 벗어났습니다.");
            }
            if (offset < this.header.Length)
            {
                int take = (int)Math.Min(count, this.header.Length - offset);
                Buffer.BlockCopy(this.header, (int)offset, buffer, bufferOffset, take);
                offset += take;
                bufferOffset += take;
                count -= take;
            }
            if (count > 0)
            {
                this.source.ReadAt(this.bodyOffset + offset - this.header.Length, buffer, bufferOffset, count);
            }
        }

        public void Dispose()
        {
            this.source.Dispose();
        }

        private static int ReadInt32(byte[] buffer, int offset)
        {
            return buffer[offset] | buffer[offset + 1] << 8 | buffer[offset + 2] << 16 | buffer[offset + 3] << 24;
        }
    }
}
