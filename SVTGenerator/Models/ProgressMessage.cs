using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SVTGenerator.Models
{
    public sealed class ProgressMessage
    {
        public int CurrentTileIndex { get; }

        public int TotalTiles { get; }
        public ProgressMessage(int currentTileIndex, int totalTiles)
        {
            CurrentTileIndex = currentTileIndex;
            TotalTiles = totalTiles;
        }
    }
}
