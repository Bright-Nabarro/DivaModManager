using System.Threading.Tasks;

namespace DivaModManager.Features.Song
{
    public static class SongLogic
    {
        public static async Task<bool> InitAsync(SongTab songTab)
        {
            await songTab.RefreshAsync();
            return true;
        }

        public static void Deactivate(SongTab songTab)
        {
            songTab.Deactivate();
        }
    }
}
