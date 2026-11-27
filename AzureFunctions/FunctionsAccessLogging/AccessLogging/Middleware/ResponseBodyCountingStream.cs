#region Usings
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
#endregion

namespace Function.AccessLogging.Middleware
{
    /// <summary>
    /// Response Body Counting Stream.
    /// </summary>
    /// <remarks>
    /// Wraps the ASP.NET Core response body stream for the duration of a function invocation and counts the bytes the function writes through it, so the access log can record the response size. Disposing the wrapper never disposes the inner response stream.
    /// </remarks>
    public class ResponseBodyCountingStream : Stream
    {
        #region Declarations
        // Private Variables
        private readonly Stream innerStream;
        #endregion

        #region Constructors
        /// <summary>
        /// Initializes a new instance of the <see cref="ResponseBodyCountingStream"/> class.
        /// </summary>
        /// <param name="innerStream">The original response body stream to delegate to.</param>
        public ResponseBodyCountingStream(Stream innerStream)
        {
            this.innerStream = innerStream;
        }
        #endregion

        #region Public Properties
        /// <summary>
        /// Gets the total number of response body bytes written so far.
        /// </summary>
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
        #endregion

        #region Public Functions
        /// <summary>
        /// Flushes the inner response stream.
        /// </summary>
        public override void Flush()
        {
            this.innerStream.Flush();
        }

        /// <summary>
        /// Flushes the inner response stream asynchronously.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return this.innerStream.FlushAsync(cancellationToken);
        }

        /// <summary>
        /// Reads bytes from the inner response stream.
        /// </summary>
        /// <param name="buffer">The destination buffer.</param>
        /// <param name="offset">The offset in the destination buffer.</param>
        /// <param name="count">The number of bytes to read.</param>
        /// <returns>The number of bytes read.</returns>
        public override int Read(byte[] buffer, int offset, int count)
        {
            return this.innerStream.Read(buffer, offset, count);
        }

        /// <summary>
        /// Reads bytes from the inner response stream into the given span.
        /// </summary>
        /// <param name="buffer">The destination span.</param>
        /// <returns>The number of bytes read.</returns>
        public override int Read(Span<byte> buffer)
        {
            return this.innerStream.Read(buffer);
        }

        /// <summary>
        /// Reads bytes from the inner response stream asynchronously.
        /// </summary>
        /// <param name="buffer">The destination buffer.</param>
        /// <param name="offset">The offset in the destination buffer.</param>
        /// <param name="count">The number of bytes to read.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task yielding the number of bytes read.</returns>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            return this.innerStream.ReadAsync(buffer, cancellationToken);
        }

        /// <summary>
        /// Sets the position within the inner response stream.
        /// </summary>
        /// <param name="offset">The new offset.</param>
        /// <param name="origin">The seek origin.</param>
        /// <returns>The new position.</returns>
        public override long Seek(long offset, SeekOrigin origin)
        {
            return this.innerStream.Seek(offset, origin);
        }

        /// <summary>
        /// Sets the length of the inner response stream.
        /// </summary>
        /// <param name="value">The new length.</param>
        public override void SetLength(long value)
        {
            this.innerStream.SetLength(value);
        }

        /// <summary>
        /// Writes bytes to the inner response stream and counts them.
        /// </summary>
        /// <param name="buffer">The source buffer.</param>
        /// <param name="offset">The offset in the source buffer.</param>
        /// <param name="count">The number of bytes to write.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            this.innerStream.Write(buffer, offset, count);
            this.BytesWritten += count;
        }

        /// <summary>
        /// Writes the given span to the inner response stream and counts the bytes.
        /// </summary>
        /// <param name="buffer">The source span.</param>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            this.innerStream.Write(buffer);
            this.BytesWritten += buffer.Length;
        }

        /// <summary>
        /// Writes bytes to the inner response stream asynchronously and counts them.
        /// </summary>
        /// <param name="buffer">The source buffer.</param>
        /// <param name="offset">The offset in the source buffer.</param>
        /// <param name="count">The number of bytes to write.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await this.innerStream.WriteAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
            this.BytesWritten += count;
        }

        /// <summary>
        /// Writes the given memory to the inner response stream asynchronously and counts the bytes.
        /// </summary>
        /// <param name="buffer">The source memory.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
        {
            await this.innerStream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            this.BytesWritten += buffer.Length;
        }
        #endregion

        #region Protected Functions
        /// <summary>
        /// Releases the wrapper without disposing the inner response stream.
        /// </summary>
        /// <param name="disposing">Whether managed disposal was requested.</param>
        protected override void Dispose(bool disposing)
        {
        }
        #endregion
    }
}
