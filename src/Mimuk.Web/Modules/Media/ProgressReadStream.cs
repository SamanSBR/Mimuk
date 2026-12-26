namespace Mimuk.Web.Modules.Media;

public sealed class ProgressReadStream(Stream inner,long total,Func<int,Task> progress):Stream
{
    private long read;
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default){var count=await inner.ReadAsync(buffer,ct);read+=count;if(count>0)await progress((int)Math.Min(100,read*100/Math.Max(1,total)));return count;}
    public override bool CanRead=>inner.CanRead;public override bool CanSeek=>false;public override bool CanWrite=>false;public override long Length=>total;public override long Position{get=>read;set=>throw new NotSupportedException();}
    public override void Flush()=>throw new NotSupportedException();public override int Read(byte[] b,int o,int c)=>throw new NotSupportedException();public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();public override void SetLength(long v)=>throw new NotSupportedException();public override void Write(byte[] b,int o,int c)=>throw new NotSupportedException();
    protected override void Dispose(bool disposing){if(disposing)inner.Dispose();base.Dispose(disposing);}public override async ValueTask DisposeAsync(){await inner.DisposeAsync();GC.SuppressFinalize(this);}
}
