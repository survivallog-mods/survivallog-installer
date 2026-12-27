using System;
using System.IO;

namespace SurvivalLog.Installer.Core.Payload
{
    public sealed class SubReadOnlyStream : Stream
    {
        private readonly Stream _baseStream;
        private readonly long _offset;
        private readonly long _length;
        private readonly bool _leaveOpen;
        private long _position;
        private bool _disposed;

        public SubReadOnlyStream(Stream baseStream, long offset, long length, bool leaveOpen = false)
        {
            if (baseStream == null)
            {
                throw new ArgumentNullException(nameof(baseStream));
            }

            if (!baseStream.CanRead || !baseStream.CanSeek)
            {
                throw new ArgumentException("Base stream must be readable and seekable.", nameof(baseStream));
            }

            if (offset < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            if (length < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(length));
            }

            if (offset > baseStream.Length - length)
            {
                throw new ArgumentOutOfRangeException(nameof(length), "Slice exceeds base stream length.");
            }

            _baseStream = baseStream;
            _offset = offset;
            _length = length;
            _leaveOpen = leaveOpen;
            _baseStream.Seek(_offset, SeekOrigin.Begin);
        }

        public override bool CanRead => !_disposed;
        public override bool CanSeek => !_disposed;
        public override bool CanWrite => false;

        public override long Length
        {
            get
            {
                ThrowIfDisposed();
                return _length;
            }
        }

        public override long Position
        {
            get
            {
                ThrowIfDisposed();
                return _position;
            }
            set
            {
                ThrowIfDisposed();
                if (value < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }

                _position = value;
            }
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ThrowIfDisposed();
            if (buffer == null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }

            if (offset < 0 || count < 0 || offset > buffer.Length - count)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            var remaining = _length - _position;
            if (remaining <= 0 || count == 0)
            {
                return 0;
            }

            var toRead = (int)Math.Min(count, remaining);
            var targetPos = _offset + _position;
            if (_baseStream.Position != targetPos)
            {
                _baseStream.Seek(targetPos, SeekOrigin.Begin);
            }

            var read = _baseStream.Read(buffer, offset, toRead);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ThrowIfDisposed();
            long target;
            switch (origin)
            {
                case SeekOrigin.Begin:
                    target = offset;
                    break;
                case SeekOrigin.Current:
                    target = _position + offset;
                    break;
                case SeekOrigin.End:
                    target = _length + offset;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(origin));
            }

            if (target < 0)
            {
                throw new IOException("Attempted to seek before the beginning of the stream.");
            }

            _position = target;
            return _position;
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                if (!_leaveOpen)
                {
                    _baseStream.Dispose();
                }
            }

            base.Dispose(disposing);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(SubReadOnlyStream));
            }
        }
    }
}
