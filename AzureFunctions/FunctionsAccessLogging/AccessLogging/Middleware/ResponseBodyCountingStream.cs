using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Function.AccessLogging.Middleware
{
    public class ResponseBodyCountingStream : Stream
    {
        private readonly Stream innerStream;

        public ResponseBodyCountingStream(Stream innerStream)
        {
            this.innerStream = innerStream;
        }

        public long BytesWritten { get; private set; }

        public override bool CanRead
        {
            get
            {
                return this.innerStream.CanRead;
            }
        }

        public override bool CanSeek
        {
            get
            {
                return this.innerStream.CanSeek;
            }
        }

        public override bool CanWrite
        {
            get
            {
                return this.innerStream.CanWrite;
            }
        }

        public override long Length
        {
            get
            {
                return this.innerStream.Length;
            }
        }

        public override long Position
        {
            get
            {
                return this.innerStream.Position;
            }

            set
            {
                this.innerStream.Position = value;
            }
        }
        public override void Flush()
        {
            this.innerStream.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return this.innerStream.FlushAsync(cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return this.innerStream.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            return this.innerStream.Read(buffer);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            return this.innerStream.ReadAsync(buffer, cancellationToken);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            return this.innerStream.Seek(offset, origin);
        }

        public override void SetLength(long value)
        {
            this.innerStream.SetLength(value);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            this.innerStream.Write(buffer, offset, count);
            this.BytesWritten += count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            this.innerStream.Write(buffer);
            this.BytesWritten += buffer.Length;
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await this.innerStream.WriteAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
            this.BytesWritten += count;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
        {
            await this.innerStream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            this.BytesWritten += buffer.Length;
        }
  
        protected override void Dispose(bool disposing)
        {
        }
    }
}
