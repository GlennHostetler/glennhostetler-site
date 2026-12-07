using System.Threading;
using System.Threading.Tasks;

namespace GlennSite.Status
{
    // Where the status numbers come from. In Azure this is Log Analytics; the tests swap in a fake.
    public interface IStatusSource
    {
        Task<StatusReport> GetReportAsync(CancellationToken cancellationToken);
    }
}
