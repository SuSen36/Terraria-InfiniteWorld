using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.JungleTileRules;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;

/// <summary>
/// 地下蘑菇地。保留母本中心间距、禁用材料和伴生菌斑。
/// </summary>
public sealed class MushroomPatchesPass : BiomePass
{
    private const int MushroomSpacing = 700;
    private const int MinYOffsetFromRock = 50;
    private const int MaxYOffsetFromBottom = 300;
    private const int CompanionCount = 5;
    private const int CompanionRadius = 40;
    private const int ExclusionRadius = 100, CenterSpacing = 500;

    public MushroomPatchesPass()
        : base("Mushroom Patches", BiomeType.Mushroom, 0.9f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {

    }

    internal override int InputVersion => ChunkGenerator.RegionalMushroomVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            MushroomField field = (MushroomField)input;
            TerrainRegionSettings settings = field._settings;
            int height = settings.Height;
            // 40格伴生偏移，最大半径和横移分别为50、25乘以世界倍率，另留扩散和刷帧边界。
            double scale = settings.Width / 4200.0 * (settings.Good && !settings.Remix ? 1.5 : 1.0);
            int reach = CompanionRadius + (int)Math.Ceiling(75 * scale) + 50;
            Dictionary<ChunkCoord, List<(Point Center, int Seed)>> candidates = new();
            field.HasCandidates = owner =>
            {
                if (!candidates.TryGetValue(owner, out List<(Point Center, int Seed)>? entries))
                {
                    entries = new();
                    int top = field.Geometry.GetChunkStartY(owner);
                    foreach ((int x, long band, int seed) in field.IntersectingBands(owner, (MushroomSpacing, CenterSpacing, reach)))
                    {
                        (double surface, double rock) = field.Region.Profile.SampleContinuousLayers(checked(field.RegionOriginX + x));
                        int min = settings.Remix ? (int)surface + 50 : (int)rock + MinYOffsetFromRock;
                        int end = settings.Remix ? (int)rock - 50 : height - MaxYOffsetFromBottom;
                        if (min >= end) continue;
                        ChunkRandomState key = new(settings.Seed, band);
                        int y = key.HashRange(field._version, 2, min, end);
                        if (y + reach >= top && y - reach < top + field.Geometry.Height)
                            entries.Add((new Point(x, y), seed));
                    }
                    candidates.Add(owner, entries);
                }
                // 沙漠、蜂蜜和颠倒种子仍有独立的本页写入，不能由菌斑空裁片代替。
                bool pending = settings.NotTheBees || settings.Remix &&
                    field.Geometry.GetChunkStartY(owner) + field.Geometry.Height > height - 375 ||
                    field.Region._desert!.Changes.ContainsKey(owner);
                foreach ((Point center, _) in entries)
                {
                    if (!field.NeedsProjection(center.X, owner)) continue;
                    pending = true;
                    break;
                }
                return pending;
            };
            field.BindSource(null, (_, owner) => field.Draw(owner, candidates[owner]));
        });
    }

    internal sealed class MushroomField : PassLayer
    {
        private readonly Rectangle _desertArea;
        private RegionalTileRunner _runner = null!;
        internal readonly List<Point> Centers = new();
        private readonly (int Low, int High)[] _ranges;
        private int _firstColumn = int.MaxValue, _lastColumn = -1;
        private int _brushSlot = -1;
        private JungleBlock _brushPage = null!;

        internal MushroomField(RegionalTileField previous, ChunkGenContext ctx) : base(previous,
            ChunkGenerator.RegionalMushroomVersion, ctx.Chunk.GeneratorVersion,
            ChunkGenPipeline.RequireInput(ctx, ChunkGenerator.RegionalMushroomVersion).Contract)
        {
            _desertArea = Region.DesertState.Underground;
            _ranges = new (int, int)[_settings.Width];
        }

        internal void Draw(ChunkCoord owner, List<(Point Center, int Seed)> candidates)
        {
            int left = checked((int)Geometry.GetChunkStartX(owner)), top = Geometry.GetChunkStartY(owner);
            int bottom = Math.Min(top + Geometry.Height, _settings.Height);
            ChunkRandomState key = new(_settings.Seed, checked(_firstChunk + owner.X));
            if (_settings.Remix && bottom > _settings.Height - 375)
            {
                for (int x = left; x < left + Geometry.Width; x++)
                {
                    int first = _settings.Height - 350 + key.HashRange(x - left, _version + 1, 0, 3);
                    for (int y = Math.Max(top, first); y < Math.Min(_settings.Height - 10, bottom); y++)
                    {
                        if (Cell(x, y).TileType == 0) Cell(x, y, true).TileType = TileID.Mud;
                    }
                }
            }
            foreach ((Point center, int seed) in candidates)
            ProjectCandidate(center.X, () =>
            {
                bool allowed = true;
                for (int x = center.X - ExclusionRadius; allowed && x < center.X + ExclusionRadius; x += 3)
                for (int y = center.Y - ExclusionRadius; y < center.Y + ExclusionRadius; y += 3)
                {
                    if ((uint)x < _settings.Width && (uint)y < _settings.Height && !_desertArea.Contains(x, y) &&
                        Cell(x, y).TileType is not (147 or 161 or 162 or 60 or 368 or 367)) continue;
                    allowed = false;
                    break;
                }
                if (!allowed) return;
                _random = new RegionalTileRunner.TrajectoryRandom(seed);
                FrameSeed = seed;
                _runner = new RegionalTileRunner(_settings, _random, PlaceRunnerMud);
                ShroomPatch(center.X, center.Y);
                for (int i = 0; i < CompanionCount; i++)
                    ShroomPatch(center.X + _random.Next(-CompanionRadius, CompanionRadius + 1),
                        center.Y + _random.Next(-CompanionRadius, CompanionRadius + 1));
                _brushSlot = -1;
                _brushPage = null!;
                if (!Centers.Contains(center))
                {
                    int index = Centers.FindIndex(existing => existing.X > center.X);
                    Centers.Insert(index < 0 ? Centers.Count : index, center);
                }
                IncludeTrial(owner);
                SpreadAndShape();
            });
            if (Region._desert!.Changes.TryGetValue(owner, out (int Index, TileSnapshot Tile)[]? desert))
                foreach ((int index, _) in desert) Include(left + index / Geometry.Height, top + index % Geometry.Height);
            if (_settings.NotTheBees)
                foreach ((int x, int y) in Region._grass.Value[owner]) Include(x, y);
            if (_lastColumn >= _firstColumn)
            {
                _random = new RegionalTileRunner.TrajectoryRandom(key.HashRange(owner.Y, _version, 0, int.MaxValue));
                SpreadAndShape();
            }
        }

        private void IncludeTrial(ChunkCoord owner)
        {
            int left = checked((int)Geometry.GetChunkStartX(owner)), top = Geometry.GetChunkStartY(owner);
            int stride = 2 * SourceRadius!.Value.Y + 1;
            for (int slot = 0; slot < _blocks.Length; slot++)
            {
                if (_blocks[slot] is not { IsTrial: true, Modified.Count: > 0 } block) continue;
                int dx = (slot / stride - SourceRadius.Value.X) * Geometry.Width;
                int dy = (slot % stride - SourceRadius.Value.Y) * Geometry.Height;
                foreach (int index in block.Modified) Include(left + dx + index / Geometry.Height, top + dy + index % Geometry.Height);
            }
        }

        private void Include(int x, int y)
        {
            _firstColumn = Math.Min(_firstColumn, x);
            _lastColumn = Math.Max(_lastColumn, x);
            ref (int Low, int High) range = ref _ranges[x];
            // High为开区间，零表示本次没有写入。相邻列只在扩散前合并一次。
            range.Low = range.High == 0 ? y : Math.Min(range.Low, y);
            range.High = Math.Max(range.High, y + 1);
        }

        // 只在一次候选试画内复用已隔离的写页。第一次写仍由Cell完成邻页隔离和首格登记。
        private ref TileSnapshot BrushCell(int x, int y)
        {
            (int column, int offset) = _columnIndex[x];
            (int row, int localY) = _rowIndex[y];
            int slot = column + row, index = offset + localY;
            if (slot != _brushSlot)
            {
                Cell(x, y, true);
                _brushPage = _blocks[BufferSlot(slot)]!;
                _brushSlot = slot;
            }
            else if (!_brushPage.Dirty[index])
            {
                _brushPage.Dirty[index] = true;
                _brushPage.Modified.Add(index);
            }
            return ref _brushPage.Tiles[index];
        }

        internal void ShroomPatch(int x, int y)
        {
            RegionalTileRunner.TrajectoryRandom trajectory = (RegionalTileRunner.TrajectoryRandom)_random;
            double scale = _settings.Width / 4200.0;
            if (_settings.Good && !_settings.Remix) scale *= 1.5;
            double size = _random.Next(80, 100) * scale, steps = _random.Next(20, 26) * scale;
            double first = steps - 1.0, cx = x, cy = y - steps * 0.3;
            double vx = _random.Next(-100, 101) * 0.005, vy = _random.Next(-200, -100) * 0.005;
            // 同一斑内只有排液，没有补液。每列保留上次已检查过的连续内段，边缘仍按原距离逐格判断。
            // cx每步累加两次vx，最大水平位移是每步一格，不能按半格预留。
            int halfWidth = (int)Math.Ceiling(size * 0.5 + steps) + 2;
            Span<(int Start, int End)> drained = stackalloc (int, int)[2 * halfWidth + 1];
            drained.Clear();
            while (size > 0.0 && steps > 0.0)
            {
                size -= _random.Next(3);
                steps--;
                double radius = size * _random.Next(80, 120) * 0.01;
                int left = Math.Max(0, (int)(cx-size*0.5)), right = Math.Min(_settings.Width, (int)(cx+size*0.5));
                int top = Math.Max(0, (int)(cy-size*0.5)), bottom = Math.Min(_settings.Height, (int)(cy+size*0.5));
                // 最外侧只可能排岩浆。范围外没有挖掘和写入，每格只消耗一次形状抽样。
                double reach = Math.Max(0, radius * 0.8);
                for (int i = left; top < bottom && i < right; i++)
                {
                    double dx = i - cx;
                    if (Math.Abs(dx) > reach + 1)
                    {
                        trajectory.Advance(bottom - top);
                        continue;
                    }
                    double dx2 = dx * dx;
                    double extent = Math.Sqrt(Math.Max(0, reach * reach - dx2)) / 2.3;
                    int firstRow = Math.Clamp((int)Math.Floor(cy - extent), top, bottom);
                    int endRow = Math.Clamp((int)Math.Ceiling(cy + extent) + 1, firstRow, bottom);
                    ref (int Start, int End) cleared = ref drained[i - x + halfWidth];
                    int innerStart = firstRow + 2, innerEnd = endRow - 2;
                    if (cleared.Start < endRow && cleared.End > firstRow)
                    {
                        // 0.4 × 1.05是随机泥刷的最大半径。外圈没有carve，每行恰好推进一次。
                        double brush = radius * 0.4 * 1.05;
                        double rows = Math.Sqrt(Math.Max(0, brush * brush - dx2)) / 2.3;
                        if (firstRow >= cleared.Start)
                            firstRow = Math.Clamp((int)Math.Floor(cy - rows), firstRow, Math.Min(endRow, cleared.End));
                        if (endRow <= cleared.End)
                            endRow = Math.Clamp((int)Math.Ceiling(cy + rows) + 1, Math.Max(firstRow, cleared.Start), endRow);
                    }
                    if (firstRow > top) trajectory.Advance(firstRow - top);
                    for (int j = firstRow; j < endRow; j++)
                    {
                        double dy = (j-cy)*2.3, distance = Math.Sqrt(dx2 + dy*dy);
                        bool carve = distance < radius*0.2 && j < cy;
                        bool paint = carve || distance < radius*0.4*(0.95 + trajectory.NextDouble()*0.1);
                        if (!paint)
                        {
                            if (distance < reach && (j < cleared.Start || j >= cleared.End) && Cell(i,j).LiquidType == LiquidID.Lava)
                                BrushCell(i,j).LiquidAmount = 0;
                            continue;
                        }
                        ref TileSnapshot tile = ref BrushCell(i,j);
                        if (tile.LiquidType == LiquidID.Lava) tile.LiquidAmount = 0;
                        if (carve) tile.HasTile = false;
                        else
                        {
                            tile.TileType = TileID.Mud;
                            if (steps == first && j > cy) tile.HasTile = true;
                        }
                        if (tile.WallType != 0) tile.WallType = 80;
                    }
                    if (innerEnd - innerStart > cleared.End - cleared.Start) cleared = (innerStart, innerEnd);
                    if (endRow < bottom) trajectory.Advance(bottom - endRow);
                }
                cx += vx; cy += vy; cx += vx;
                vx += _random.Next(-100, 110)*0.005;
                vy -= _random.Next(110)*0.005;
                vx = vx < 0.0 ? -0.5 : 0.5;
                vy = Math.Clamp(vy,-0.5,0.5);
                for (int i = 0; i < 2; i++)
                {
                    int col, row;
                    int tries = 0;
                    do
                    {
                        col = (int)cx + _random.Next(-20,20);
                        row = (int)cy + _random.Next(0,20);
                        if (++tries == 800) break;
                    }
                    while ((uint)col >= _settings.Width || (uint)row >= _settings.Height ||
                        !Cell(col,row).HasTile && Cell(col,row).TileType != TileID.Mud);
                    if (tries == 800) continue;
                    _runner.Run((col,row), (_random.Next(10,20), _random.Next(10,20), 0.0, 2.0), noYChange:true, mud:true);
                }
            }
        }

        private void PlaceRunnerMud(int x, int y, bool lava)
        {
            ref TileSnapshot tile = ref BrushCell(x,y);
            bool resist = tile.TileType is 45 or 147 or 189 or 190 or 196 or 460 or 396 or 400 or 401 or 397 or 398 or 399 or 404 or 368 or 367 or 226 or 237 ||
                tile.TileType == Sand && _desertArea.Contains(x,y) || tile.TileType == 1 && y < _region._worldSurface + _random.Next(-50,50);
            if (!resist) tile.TileType = TileID.Mud;
            if (y > _region._holeWaterLine && tile.LiquidAmount > 0)
            {
                tile.LiquidAmount = 0;
                if (tile.LiquidType == LiquidID.Lava) tile.LiquidType = (ushort)LiquidID.Water;
            }
        }

        internal void SpreadAndShape()
        {
            int width = _settings.Width, height = _settings.Height;
            SortedSet<int> grass = new();
            for (int x = Math.Max(0, _firstColumn - 1); x <= Math.Min(width - 1, _lastColumn + 1); x++)
            {
                int low = height, high = -1;
                for (int col = Math.Max(0, x - 1); col <= Math.Min(width - 1, x + 1); col++)
                {
                    (int start, int end) = _ranges[col];
                    if (end == 0) continue;
                    low = Math.Min(low, start - 1);
                    high = Math.Max(high, end);
                }
                (int column, int offset) = _columnIndex[x];
                int stride = Geometry.Height;
                bool interior = offset > 0 && offset + stride < Geometry.Width * stride;
                int pageEnd = -1, buffer = -1;
                JungleBlock page = null!;
                for (int y = Math.Max(_region._worldSurface, low); y <= Math.Min(height - 1, high); y++)
                {
                    if (y >= pageEnd)
                    {
                        (int row, int localY) = _rowIndex[y];
                        buffer = BufferSlot(column + row);
                        page = _blocks[buffer] ??= LoadInput(Geometry.GetChunkCoord(x, y));
                        pageEnd = y - localY + stride;
                    }
                    int index = offset + y + stride - pageEnd;
                    ref TileSnapshot tile = ref page.Tiles[index];
                    if (!tile.HasTile) continue;
                    if (tile.TileType == TileID.Mud && x >= 50 && x < width-50 && y >= 50 && y < height-50)
                    {
                        bool exposed = false;
                        bool onPage = interior && y > pageEnd - stride && y + 1 < pageEnd;
                        for (int col = -1; col <= 1; col++)
                            for (int row = -1; row <= 1; row++)
                            {
                                ref readonly TileSnapshot near = ref (onPage ? ref page.Tiles[index + col * stride + row] : ref Cell(x + col,y + row));
                                if (!near.HasTile || near.TileType is 165 or 187 or 484 or 485) exposed = true;
                                if (near.LiquidType == LiquidID.Lava && near.LiquidAmount > 0) { exposed = false; break; }
                            }
                        if (exposed)
                        {
                            tile = ref Cell(x,y,true);
                            page = _blocks[buffer]!;
                            tile.TileType = TileID.MushroomGrass;
                            tile.TileColor = 0;
                            tile.InvisibleBlock = tile.FullbrightBlock = false;
                        }
                    }
                    if (tile.TileType == TileID.MushroomGrass) grass.Add(x*height+y);
                }
            }
            if (_lastColumn >= _firstColumn) Array.Clear(_ranges, _firstColumn, _lastColumn - _firstColumn + 1);
            _firstColumn = int.MaxValue;
            _lastColumn = -1;
            while (grass.Count != 0)
            {
                int index = grass.Min;
                grass.Remove(index);
                int x = index/height, y = index%height;
                ref TileSnapshot center = ref Cell(x,y);
                if (!center.HasTile || center.TileType != TileID.MushroomGrass || x < 2 || x >= width - 2 || y < 2 || y >= height - 2) continue;
                for (int col=x-1; col<=x+1; col++)
                    for (int row=y-1; row<=y+1; row++)
                    {
                        // 实格两侧皆空才挖，空格两侧皆实才填。横向命中后不再检查纵向支撑。
                        bool occupied = Cell(col,row).HasTile;
                        bool horizontal = Cell(col-1,row).HasTile != occupied && Cell(col+1,row).HasTile != occupied;
                        if (!horizontal && (Cell(col,row-1).HasTile == occupied || Cell(col,row+1).HasTile == occupied)) continue;

                        ref TileSnapshot tile = ref Cell(col,row,true);
                        if (occupied)
                        {
                            tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
                            tile.TileColor = tile.TileFrameNumber = 0;
                            tile.TileType = 0;
                            tile.FrameX = tile.FrameY = -1;
                            SquareFrame(col,row);
                        }
                        else
                        {
                            tile.HasTile = true;
                            tile.HalfBlock = false;
                            tile.FrameX = tile.FrameY = 0;
                            tile.TileType = TileID.Mud;
                            SquareFrame(col,row);
                            for (int sign=-1; sign<=1; sign+=2)
                            {
                                int nearX = col+(horizontal ? sign : 0), nearY = y+(horizontal ? 0 : sign);
                                if (Cell(nearX,nearY).TileType == TileID.MushroomGrass) Cell(nearX,nearY,true).TileType = TileID.Mud;
                            }
                        }
                    }
                if (_random.Next(4) != 0) continue;
                int nx=x+_random.Next(-20,21), ny=y+_random.Next(-20,21);
                if ((uint)nx >= width || (uint)ny >= height || Cell(nx,ny).TileType != TileID.Mud) continue;
                ref TileSnapshot spread = ref Cell(nx,ny,true);
                spread.TileType = TileID.MushroomGrass;
                if (ny >= _region._worldSurface && nx*height+ny > index && spread.HasTile) grass.Add(nx*height+ny);
            }
        }

        private void CheckStoneDecoration(int x, int y)
        {
            TileSnapshot part = Cell(x, y);
            bool single = part.FrameY is 72 or 90;
            bool ceiling = part.FrameY is 72 or 18 or 0;
            int top = part.FrameY is 18 or 54 ? y - 1 : y;
            int height = single ? 1 : 2;
            TileSnapshot support = Cell(x, ceiling ? top - 1 : top + height);
            int style = support.TileType switch
            {
                TileID.Stone => 1, TileID.SnowBlock or TileID.IceBlock => 0,
                TileID.Sandstone or TileID.HardenedSand => 7, TileID.Granite => 8, TileID.Marble => 9,
                TileID.FleshIce => 12, TileID.HallowedIce => 10, TileID.CorruptIce => 11,
                TileID.Pearlstone or TileID.HallowHardenedSand or TileID.HallowSandstone => 4,
                TileID.Ebonstone or TileID.CorruptHardenedSand or TileID.CorruptSandstone => 5,
                TileID.Crimstone or TileID.CrimsonHardenedSand or TileID.CrimsonSandstone => 6,
                _ when _settings.DecorationRules.Moss[support.TileType] => 1, _ => -1
            };
            bool valid = support.HasTile && !support.Inactive && !support.HalfBlock && support.Slope == 0 &&
                IsJunglePassSolid(support.TileType) && style >= 0 && part.FrameX / 54 is 0 or 1 or (>= 4 and <= 12);
            if (!single) valid &= Cell(x, top).TileType == Cell(x, top + 1).TileType && Cell(x, top).FrameX == Cell(x, top + 1).FrameX;
            if (valid && part.FrameX / 54 != style)
            {
                short frame = (short)(style * 54 + _random.Next(3) * 18);
                for (int row = top; row < top + height; row++) Cell(x, row, true).FrameX = frame;
            }
            else if (!valid)
            {
                // 母本TileFrame对165仍递归调用CheckTight，不能用destroyObject跳过相邻装饰。
                for (int row = top; row < top + height; row++)
                {
                    if (!Cell(x, row).HasTile || Cell(x, row).TileType != Cell(x, y).TileType) continue;
                    ref TileSnapshot tile = ref Cell(x, row, true);
                    tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
                    tile.FrameX = tile.FrameY = -1;
                    tile.TileType = tile.TileFrameNumber = tile.TileColor = 0;
                    SquareFrame(x, row);
                }
            }
        }

        private void SquareFrame(int x, int y)
        {
            for (int col = x-1; col <= x+1; col++)
                for (int row = y-1; row <= y+1; row++)
                {
                    if (Cell(col, row).HasTile && Cell(col, row).TileType == TileID.Stalactite)
                    {
                        this.Frame(col, row, col == x && row == y);
                        CheckStoneDecoration(col, row);
                    }
                    else this.Frame(col,row,col==x && row==y);
                }
        }
    }
}
