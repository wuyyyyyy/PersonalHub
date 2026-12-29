using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PersonalHub.Modules.Screenshot {
    internal enum StitchStatus {
        Initialized,
        Appended,
        NoChange,
        MatchFailed,
        MaxHeightReached
    }

    internal sealed class ScrollStitcher : IDisposable {
        private const int MaxTotalHeight = 16000;
        private const int ProfileBins = 16;

        private sealed class Slice {
            public Bitmap Image;
            public int SourceTop;
            public int Height;
        }

        private struct RowSig {
            public int MeanLum;
            public int EdgeSum;
            public int Bin0, Bin1, Bin2, Bin3, Bin4, Bin5, Bin6, Bin7;
            public int Bin8, Bin9, Bin10, Bin11, Bin12, Bin13, Bin14, Bin15;
        }

        private struct ShiftCandidate {
            public int Shift;
            public double CoarseScore;
        }

        private struct OverlapMetrics {
            public double AllMad;
            public double FgMad;
            public double FgBadRatio;
            public double SubFgMad;      // 垂直 ±1px 亚像素容差前景误差（兼容浏览器/Electron 0.5px 平滑滚动）
            public double SubFgBadRatio; // 垂直 ±1px 亚像素容差失配比例
            public int FgSamples;
            public int TotalSamples;
        }

        private readonly List<Slice> _slices = new List<Slice>();
        private Bitmap _prevFrame;
        private byte[] _prevPixels;
        private int _prevStride;
        private int _width;
        private int _frameHeight;
        private int _totalHeight;
        private int _stickyBottomHeight;
        private Bitmap _lastFooterBitmap;

        public int Width { get { return _width; } }
        public int TotalHeight { get { return _totalHeight; } }
        public bool HasFrames { get { return _slices.Count > 0; } }

        public StitchStatus AddFrame(Bitmap frame) {
            if (frame == null) return StitchStatus.MatchFailed;

            if (_prevFrame == null) {
                _width = frame.Width;
                _frameHeight = frame.Height;
                _prevFrame = Clone32bpp(frame);
                _prevPixels = CopyPixels(_prevFrame, out _prevStride);
                _slices.Add(new Slice { Image = Clone32bpp(frame), SourceTop = 0, Height = frame.Height });
                _totalHeight = frame.Height;
                return StitchStatus.Initialized;
            }

            if (frame.Width != _width || frame.Height != _frameHeight) {
                return StitchStatus.MatchFailed;
            }
            if (_totalHeight >= MaxTotalHeight) {
                return StitchStatus.MaxHeightReached;
            }

            Bitmap curr = Clone32bpp(frame);
            int currStride;
            byte[] currPixels = CopyPixels(curr, out currStride);

            // 排除右侧滚动条区域
            int scrollbarSkip = Math.Min(22, Math.Max(8, _width / 12));
            int matchWidth = Math.Max(16, _width - scrollbarSkip);
            int sampleStepX = Math.Max(1, matchWidth / 160);

            // 1. 快速整帧无变化短路
            if (ComputeRegionMad(_prevPixels, _prevStride, currPixels, currStride, 0, 0, _frameHeight, matchWidth, Math.Max(sampleStepX, matchWidth / 64)) < 1.0) {
                curr.Dispose();
                return StitchStatus.NoChange;
            }

            // 估算整帧背景主亮度（用于区分“前景文字/固定灰栏”与纯色页面空白背景）
            int bgLum = EstimateBackgroundLum(_prevPixels, _prevStride, 0, _frameHeight, matchWidth);

            // 2. 检测本帧相对上一帧的固定顶栏/底栏（支持带纯色灰底填充的固定栏，同时排除纯页面背景空白）
            int stickyTop = DetectStaticTop(_prevPixels, _prevStride, currPixels, currStride, matchWidth, sampleStepX, _frameHeight, bgLum);
            int stickyBottom = DetectStaticBottom(_prevPixels, _prevStride, currPixels, currStride, matchWidth, sampleStepX, _frameHeight, stickyTop, bgLum);

            // 若之前已稳定检测到固定底栏，保持兼容但不让偶发静止文本无限扩张底栏
            int effectiveBottomSticky = stickyBottom;
            if (_stickyBottomHeight > 0 && stickyBottom >= _stickyBottomHeight - 4 && stickyBottom <= _stickyBottomHeight + 4) {
                effectiveBottomSticky = _stickyBottomHeight;
            }

            int dynTop = stickyTop;
            int dynBottom = _frameHeight - effectiveBottomSticky;
            int dynH = dynBottom - dynTop;
            if (dynH < 32) {
                curr.Dispose();
                return StitchStatus.NoChange;
            }

            // 3. 计算 shift = 0（未滚动）的前景误差基准：屏蔽悬停按钮、光标闪烁、小动效引起的误触发
            OverlapMetrics zeroMetrics = EvaluateShift(
                _prevPixels, _prevStride, currPixels, currStride,
                dynTop, dynBottom, 0, matchWidth, sampleStepX, bgLum
            );
            if (zeroMetrics.AllMad < 1.2 || (zeroMetrics.FgSamples >= 40 && zeroMetrics.FgMad < 4.5 && zeroMetrics.FgBadRatio < 0.05)) {
                curr.Dispose();
                return StitchStatus.NoChange;
            }

            // 4. 构建行特征（16 分区水平亮度分布 + 水平梯度能量），同时搜索向下(+shift)与向上(-shift)候选位移
            RowSig[] prevSig = BuildRowSignatures(_prevPixels, _prevStride, dynTop, dynH, matchWidth);
            RowSig[] currSig = BuildRowSignatures(currPixels, currStride, dynTop, dynH, matchWidth);

            int minShift = 4;
            int minOverlapH = Math.Max(28, Math.Min(dynH / 4, (dynH * 18) / 100));
            int maxShift = dynH - minOverlapH;
            if (maxShift < minShift) {
                curr.Dispose();
                return StitchStatus.MatchFailed;
            }

            // 4a. 检查是否存在更优的向上滚动/底部回弹位移（-shift）：若画面实际在往上回退，直接忽略并不更新 _prevFrame，避免倒灌重复内容
            int bestUpShift;
            OverlapMetrics bestUpMetrics;
            bool hasStrongUpward = FindBestDirectionalShift(
                _prevPixels, _prevStride, currPixels, currStride,
                prevSig, currSig, dynTop, dynBottom,
                minShift, maxShift, -1,
                matchWidth, sampleStepX, bgLum,
                out bestUpShift, out bestUpMetrics
            );

            // 4b. 搜索向下滚动位移（+shift）
            int bestDownShift;
            OverlapMetrics bestDownMetrics;
            double secondDownFgMad;
            bool hasDownward = FindBestDownwardShift(
                _prevPixels, _prevStride, currPixels, currStride,
                prevSig, currSig, dynTop, dynBottom,
                minShift, maxShift,
                matchWidth, sampleStepX, bgLum,
                out bestDownShift, out bestDownMetrics, out secondDownFgMad
            );

            if (hasStrongUpward && (!hasDownward || bestUpMetrics.SubFgMad <= bestDownMetrics.SubFgMad)) {
                // 画面正在向上回滚或触底回弹：不追加且保留 _prevFrame 作为最底水位线
                curr.Dispose();
                return StitchStatus.NoChange;
            }

            if (!hasDownward || bestDownShift <= 0) {
                curr.Dispose();
                return StitchStatus.MatchFailed;
            }

            // 5. 严格防误匹配门控（核心防重复 + 兼容 Electron/Chrome 0.5px 平滑滚动）：
            //    采用垂直 ±1px 亚像素容差 SubFgMad/SubFgBadRatio 作为准入门控：
            //    - 真实滚动即便存在 0.5px 平滑滚动重采样或 ClearType 抖动，SubFgMad 仍极低(<10)、SubFgBadRatio 极低(<0.12)
            //    - 错位段落/相似代码框/空白对空白即便放宽 ±1px，文字笔画依然完全对不上，SubFgMad 仍高达 40~90、SubFgBadRatio > 0.45
            int minFgSupport = bestDownMetrics.SubFgMad < 4.0 ? 45 : 90;
            if (bestDownMetrics.FgSamples < minFgSupport) {
                curr.Dispose();
                return StitchStatus.MatchFailed;
            }
            if (bestDownMetrics.AllMad > 8.5 || bestDownMetrics.SubFgMad > 16.0 || bestDownMetrics.SubFgBadRatio > 0.16) {
                curr.Dispose();
                return StitchStatus.MatchFailed;
            }
            if (zeroMetrics.FgSamples >= 40 && bestDownMetrics.SubFgMad > zeroMetrics.SubFgMad * 0.50) {
                curr.Dispose();
                return StitchStatus.NoChange;
            }
            if (bestDownMetrics.SubFgMad > 3.5 && secondDownFgMad < bestDownMetrics.SubFgMad * 1.40 + 3.0) {
                curr.Dispose();
                return StitchStatus.MatchFailed;
            }

            // 仅在确认发生真实向下滚动后，才锁定首帧的固定底栏高度
            if (_slices.Count == 1 && stickyBottom >= 12 && stickyBottom < _frameHeight / 3) {
                _stickyBottomHeight = stickyBottom;
                if (_slices[0].Height > _stickyBottomHeight + 20) {
                    _slices[0].Height -= _stickyBottomHeight;
                    _totalHeight -= _stickyBottomHeight;
                }
            }
            if (_stickyBottomHeight > 0 && _stickyBottomHeight < _frameHeight / 3) {
                if (_lastFooterBitmap != null) _lastFooterBitmap.Dispose();
                _lastFooterBitmap = Crop32bpp(curr, _frameHeight - _stickyBottomHeight, _stickyBottomHeight);
            }

            int appendStart = (_frameHeight - _stickyBottomHeight) - bestDownShift;
            if (appendStart < 0) appendStart = 0;
            int appendHeight = Math.Min(bestDownShift, MaxTotalHeight - _totalHeight);
            if (appendStart + appendHeight > _frameHeight) {
                appendHeight = _frameHeight - appendStart;
            }
            if (appendHeight <= 0) {
                curr.Dispose();
                return StitchStatus.MaxHeightReached;
            }

            Bitmap sliceBmp = Crop32bpp(curr, appendStart, appendHeight);
            _slices.Add(new Slice { Image = sliceBmp, SourceTop = 0, Height = appendHeight });
            _totalHeight += appendHeight;

            _prevFrame.Dispose();
            _prevFrame = curr;
            _prevPixels = currPixels;
            _prevStride = currStride;

            return _totalHeight >= MaxTotalHeight ? StitchStatus.MaxHeightReached : StitchStatus.Appended;
        }

        private static bool FindBestDownwardShift(
            byte[] prev, int pStride,
            byte[] curr, int cStride,
            RowSig[] prevSig, RowSig[] currSig,
            int dynTop, int dynBottom,
            int minShift, int maxShift,
            int matchW, int stepX, int bgLum,
            out int bestShift,
            out OverlapMetrics bestMetrics,
            out double secondBestFgMad
        ) {
            bestShift = -1;
            bestMetrics = default(OverlapMetrics);
            secondBestFgMad = double.MaxValue;

            List<ShiftCandidate> candidates = CollectCoarseCandidates(prevSig, currSig, minShift, maxShift, +1, 14);
            if (candidates.Count == 0) return false;

            // 对粗筛候选做精确的前景+全重叠评估，并在最优候选附近 ±3px 做精细局部搜索消除采样量化误差
            var evaluated = new Dictionary<int, OverlapMetrics>();
            double bestFg = double.MaxValue;

            for (int i = 0; i < candidates.Count; i++) {
                int s = candidates[i].Shift;
                OverlapMetrics m = EvaluateShift(prev, pStride, curr, cStride, dynTop, dynBottom, s, matchW, stepX, bgLum);
                evaluated[s] = m;
                if (m.FgSamples >= 40 && IsBetterMetric(m, bestMetrics, bestShift < 0)) {
                    bestShift = s;
                    bestMetrics = m;
                    bestFg = m.FgMad;
                }
            }

            if (bestShift > 0) {
                int center = bestShift;
                for (int d = -3; d <= 3; d++) {
                    int s = center + d;
                    if (s < minShift || s > maxShift || evaluated.ContainsKey(s)) continue;
                    OverlapMetrics m = EvaluateShift(prev, pStride, curr, cStride, dynTop, dynBottom, s, matchW, stepX, bgLum);
                    evaluated[s] = m;
                    if (m.FgSamples >= 40 && IsBetterMetric(m, bestMetrics, false)) {
                        bestShift = s;
                        bestMetrics = m;
                        bestFg = m.FgMad;
                    }
                }
            }

            if (bestShift <= 0) return false;

            // 计算远离 bestShift（距离 > 6px）的次优候选亚像素前景误差，用于判定是否属于重复周期图案/歧义匹配
            foreach (var kv in evaluated) {
                if (Math.Abs(kv.Key - bestShift) <= 6) continue;
                if (kv.Value.FgSamples >= 40 && kv.Value.SubFgMad < secondBestFgMad) {
                    secondBestFgMad = kv.Value.SubFgMad;
                }
            }

            return true;
        }

        private static bool FindBestDirectionalShift(
            byte[] prev, int pStride,
            byte[] curr, int cStride,
            RowSig[] prevSig, RowSig[] currSig,
            int dynTop, int dynBottom,
            int minShift, int maxShift, int sign,
            int matchW, int stepX, int bgLum,
            out int bestShift,
            out OverlapMetrics bestMetrics
        ) {
            bestShift = 0;
            bestMetrics = default(OverlapMetrics);

            List<ShiftCandidate> candidates = CollectCoarseCandidates(prevSig, currSig, minShift, maxShift, sign, 6);
            if (candidates.Count == 0) return false;

            bool found = false;
            for (int i = 0; i < candidates.Count; i++) {
                int signedShift = candidates[i].Shift * sign;
                OverlapMetrics m = EvaluateShift(prev, pStride, curr, cStride, dynTop, dynBottom, signedShift, matchW, stepX, bgLum);
                if (m.FgSamples >= 40 && IsBetterMetric(m, bestMetrics, !found)) {
                    found = true;
                    bestShift = signedShift;
                    bestMetrics = m;
                }
            }

            return found && bestMetrics.AllMad < 8.5 && bestMetrics.SubFgMad < 14.0 && bestMetrics.SubFgBadRatio < 0.16;
        }

        private static bool IsBetterMetric(OverlapMetrics cand, OverlapMetrics currentBest, bool forceFirst) {
            if (forceFirst) return true;
            // 主排序使用亚像素容差前景误差，亚像素误差接近时用精确 FgMad 选出最锐利的整数位移
            if (cand.SubFgMad < currentBest.SubFgMad - 0.35) return true;
            if (Math.Abs(cand.SubFgMad - currentBest.SubFgMad) <= 0.35) {
                if (cand.FgMad < currentBest.FgMad - 0.15) return true;
                if (Math.Abs(cand.FgMad - currentBest.FgMad) <= 0.15 && cand.AllMad < currentBest.AllMad) return true;
            }
            return false;
        }

        private static List<ShiftCandidate> CollectCoarseCandidates(
            RowSig[] prevSig, RowSig[] currSig,
            int minShift, int maxShift, int sign, int topK
        ) {
            int dynH = prevSig.Length;
            var all = new List<ShiftCandidate>();

            for (int shift = minShift; shift <= maxShift; shift++) {
                int overlap = dynH - shift;
                if (overlap < 24) break;

                int pStart = sign > 0 ? shift : 0;
                int cStart = sign > 0 ? 0 : shift;
                int stepY = overlap > 120 ? 2 : 1;

                long diffSum = 0;
                long activeRows = 0;
                long totalRows = 0;

                for (int r = 0; r < overlap; r += stepY) {
                    RowSig a = prevSig[pStart + r];
                    RowSig b = currSig[cStart + r];
                    bool hasEdge = (a.EdgeSum > 60 || b.EdgeSum > 60);
                    int rowDiff = RowSigDiff(a, b);
                    if (hasEdge) {
                        // 对含文字/线条的行施加更高权重，防止纯黑/纯白空白段主导打分
                        diffSum += rowDiff * 3L;
                        activeRows++;
                    } else {
                        diffSum += rowDiff;
                    }
                    totalRows++;
                }

                // 重叠区必须包含一定数量有纹理的行，否则拒绝纯空白对齐（允许单行文字穿过较大空白区）
                if (activeRows < Math.Max(3, totalRows / 80)) continue;

                double denom = (activeRows * 3.0) + (totalRows - activeRows);
                double score = denom > 0 ? (diffSum / denom) : double.MaxValue;
                all.Add(new ShiftCandidate { Shift = shift, CoarseScore = score });
            }

            all.Sort((x, y) => x.CoarseScore.CompareTo(y.CoarseScore));

            // 按非极大值抑制选出彼此间隔 >= 4px 的前 topK 个不同峰，保证真位移与潜在次优峰都会进入精确像素验证
            var picked = new List<ShiftCandidate>(topK);
            for (int i = 0; i < all.Count && picked.Count < topK; i++) {
                int s = all[i].Shift;
                bool nearExisting = false;
                for (int j = 0; j < picked.Count; j++) {
                    if (Math.Abs(picked[j].Shift - s) <= 3) {
                        nearExisting = true;
                        break;
                    }
                }
                if (!nearExisting) {
                    picked.Add(all[i]);
                }
            }
            return picked;
        }

        private static RowSig[] BuildRowSignatures(byte[] pixels, int stride, int dynTop, int dynH, int matchW) {
            var sigs = new RowSig[dynH];
            int stepX = Math.Max(1, matchW / 128);

            for (int r = 0; r < dynH; r++) {
                int row = (dynTop + r) * stride;
                int[] bins = new int[ProfileBins];
                int[] counts = new int[ProfileBins];
                long lumSum = 0;
                int totalPts = 0;
                int edgeSum = 0;
                int prevLum = -1;

                for (int x = 0; x < matchW; x += stepX) {
                    int idx = row + x * 4;
                    int lum = (pixels[idx + 2] * 77 + pixels[idx + 1] * 150 + pixels[idx] * 29) >> 8;
                    lumSum += lum;
                    totalPts++;
                    if (prevLum >= 0) {
                        int d = Math.Abs(lum - prevLum);
                        if (d > 10) edgeSum += d;
                    }
                    prevLum = lum;

                    int b = (x * ProfileBins) / matchW;
                    if (b >= ProfileBins) b = ProfileBins - 1;
                    bins[b] += lum;
                    counts[b]++;
                }

                for (int b = 0; b < ProfileBins; b++) {
                    if (counts[b] > 0) bins[b] /= counts[b];
                }

                sigs[r] = new RowSig {
                    MeanLum = totalPts > 0 ? (int)(lumSum / totalPts) : 0,
                    EdgeSum = edgeSum,
                    Bin0 = bins[0], Bin1 = bins[1], Bin2 = bins[2], Bin3 = bins[3],
                    Bin4 = bins[4], Bin5 = bins[5], Bin6 = bins[6], Bin7 = bins[7],
                    Bin8 = bins[8], Bin9 = bins[9], Bin10 = bins[10], Bin11 = bins[11],
                    Bin12 = bins[12], Bin13 = bins[13], Bin14 = bins[14], Bin15 = bins[15]
                };
            }
            return sigs;
        }

        private static int RowSigDiff(RowSig a, RowSig b) {
            int d =
                Math.Abs(a.Bin0 - b.Bin0) + Math.Abs(a.Bin1 - b.Bin1) + Math.Abs(a.Bin2 - b.Bin2) + Math.Abs(a.Bin3 - b.Bin3) +
                Math.Abs(a.Bin4 - b.Bin4) + Math.Abs(a.Bin5 - b.Bin5) + Math.Abs(a.Bin6 - b.Bin6) + Math.Abs(a.Bin7 - b.Bin7) +
                Math.Abs(a.Bin8 - b.Bin8) + Math.Abs(a.Bin9 - b.Bin9) + Math.Abs(a.Bin10 - b.Bin10) + Math.Abs(a.Bin11 - b.Bin11) +
                Math.Abs(a.Bin12 - b.Bin12) + Math.Abs(a.Bin13 - b.Bin13) + Math.Abs(a.Bin14 - b.Bin14) + Math.Abs(a.Bin15 - b.Bin15);
            d += Math.Abs(a.EdgeSum - b.EdgeSum) / 16;
            return d;
        }

        private static int EstimateBackgroundLum(byte[] pixels, int stride, int dynTop, int dynBottom, int matchW) {
            int[] hist = new int[32];
            int stepY = Math.Max(1, (dynBottom - dynTop) / 48);
            int stepX = Math.Max(1, matchW / 48);

            for (int y = dynTop; y < dynBottom; y += stepY) {
                int row = y * stride;
                for (int x = 0; x < matchW; x += stepX) {
                    int idx = row + x * 4;
                    int lum = (pixels[idx + 2] * 77 + pixels[idx + 1] * 150 + pixels[idx] * 29) >> 8;
                    hist[lum >> 3]++;
                }
            }

            int modeBin = 0;
            int modeCnt = -1;
            for (int i = 0; i < 32; i++) {
                if (hist[i] > modeCnt) {
                    modeCnt = hist[i];
                    modeBin = i;
                }
            }
            return modeBin * 8 + 4;
        }

        private static OverlapMetrics EvaluateShift(
            byte[] prev, int pStride,
            byte[] curr, int cStride,
            int dynTop, int dynBottom,
            int signedShift,
            int matchW, int stepX, int bgLum
        ) {
            int dynH = dynBottom - dynTop;
            int absShift = Math.Abs(signedShift);
            int overlapH = dynH - absShift;
            if (overlapH <= 0) {
                return new OverlapMetrics { AllMad = 255.0, FgMad = 255.0, FgBadRatio = 1.0, SubFgMad = 255.0, SubFgBadRatio = 1.0 };
            }

            int prevY0 = signedShift >= 0 ? (dynTop + absShift) : dynTop;
            int currY0 = signedShift >= 0 ? dynTop : (dynTop + absShift);
            int stepY = overlapH > 180 ? 3 : (overlapH > 70 ? 2 : 1);

            long allDiffSum = 0;
            int allPixels = 0;
            long fgDiffSum = 0;
            long subFgDiffSum = 0;
            int fgPixels = 0;
            int fgBadPixels = 0;
            int subFgBadPixels = 0;

            for (int r = 0; r < overlapH; r += stepY) {
                int py = prevY0 + r;
                int cy = currY0 + r;
                int pRow = py * pStride;
                int pRowUp = (py > dynTop ? (py - 1) : py) * pStride;
                int pRowDn = (py + 1 < dynBottom ? (py + 1) : py) * pStride;
                int cRow = cy * cStride;
                int cRowUp = (cy > dynTop ? (cy - 1) : cy) * cStride;
                int cRowDn = (cy + 1 < dynBottom ? (cy + 1) : cy) * cStride;

                for (int x = 0; x < matchW; x += stepX) {
                    int idx = x * 4;
                    int pb = prev[pRow + idx], pg = prev[pRow + idx + 1], pr = prev[pRow + idx + 2];
                    int cb = curr[cRow + idx], cg = curr[cRow + idx + 1], cr = curr[cRow + idx + 2];

                    int diff3 = Math.Abs(pb - cb) + Math.Abs(pg - cg) + Math.Abs(pr - cr);
                    allDiffSum += diff3;
                    allPixels++;

                    int pLum = (pr * 77 + pg * 150 + pb * 29) >> 8;
                    int cLum = (cr * 77 + cg * 150 + cb * 29) >> 8;
                    if (Math.Abs(pLum - bgLum) > 18 || Math.Abs(cLum - bgLum) > 18) {
                        fgDiffSum += diff3;
                        fgPixels++;
                        if (diff3 > 78) {
                            fgBadPixels++;
                        }

                        // Birchfield-Tomasi 垂直 1-2-1 平滑 + ±1px 区间距离：
                        // 即使 1px 细白字经 0.5px 平滑滚动双线性重采样变淡，对称区间距离仍极小；
                        // 而错位段落/空白/相似代码框文字笔画完全缺失，对称区间距离依然很大。
                        int pUpLum = (prev[pRowUp + idx + 2] * 77 + prev[pRowUp + idx + 1] * 150 + prev[pRowUp + idx] * 29) >> 8;
                        int pDnLum = (prev[pRowDn + idx + 2] * 77 + prev[pRowDn + idx + 1] * 150 + prev[pRowDn + idx] * 29) >> 8;
                        int cUpLum = (curr[cRowUp + idx + 2] * 77 + curr[cRowUp + idx + 1] * 150 + curr[cRowUp + idx] * 29) >> 8;
                        int cDnLum = (curr[cRowDn + idx + 2] * 77 + curr[cRowDn + idx + 1] * 150 + curr[cRowDn + idx] * 29) >> 8;

                        int pSmooth = (pUpLum + pLum * 2 + pDnLum) >> 2;
                        int cSmooth = (cUpLum + cLum * 2 + cDnLum) >> 2;

                        int pMin = Math.Min(pSmooth, Math.Min((pUpLum + pLum) >> 1, (pDnLum + pLum) >> 1));
                        int pMax = Math.Max(pSmooth, Math.Max((pUpLum + pLum) >> 1, (pDnLum + pLum) >> 1));
                        int cMin = Math.Min(cSmooth, Math.Min((cUpLum + cLum) >> 1, (cDnLum + cLum) >> 1));
                        int cMax = Math.Max(cSmooth, Math.Max((cUpLum + cLum) >> 1, (cDnLum + cLum) >> 1));

                        int d1 = cSmooth < pMin ? (pMin - cSmooth) : (cSmooth > pMax ? (cSmooth - pMax) : 0);
                        int d2 = pSmooth < cMin ? (cMin - pSmooth) : (pSmooth > cMax ? (pSmooth - cMax) : 0);
                        int subDiffLum = d1 > d2 ? d1 : d2;

                        subFgDiffSum += subDiffLum * 3;
                        if (subDiffLum > 26) {
                            subFgBadPixels++;
                        }
                    }
                }
            }

            return new OverlapMetrics {
                AllMad = allPixels > 0 ? (double)allDiffSum / (allPixels * 3.0) : 255.0,
                FgMad = fgPixels > 0 ? (double)fgDiffSum / (fgPixels * 3.0) : 255.0,
                FgBadRatio = fgPixels > 0 ? (double)fgBadPixels / fgPixels : 1.0,
                SubFgMad = fgPixels > 0 ? (double)subFgDiffSum / (fgPixels * 3.0) : 255.0,
                SubFgBadRatio = fgPixels > 0 ? (double)subFgBadPixels / fgPixels : 1.0,
                FgSamples = fgPixels,
                TotalSamples = allPixels
            };
        }

        public Bitmap BuildResult() {
            if (_slices.Count == 0) return null;

            int finalHeight = _totalHeight + (_lastFooterBitmap != null ? _lastFooterBitmap.Height : 0);
            var result = new Bitmap(_width, finalHeight, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result)) {
                int y = 0;
                for (int i = 0; i < _slices.Count; i++) {
                    Slice s = _slices[i];
                    g.DrawImage(
                        s.Image,
                        new Rectangle(0, y, _width, s.Height),
                        new Rectangle(0, s.SourceTop, _width, s.Height),
                        GraphicsUnit.Pixel
                    );
                    y += s.Height;
                }
                if (_lastFooterBitmap != null) {
                    g.DrawImage(_lastFooterBitmap, 0, y, _width, _lastFooterBitmap.Height);
                }
            }
            return result;
        }

        public Bitmap BuildPreviewThumbnail(int maxWidth, int maxHeight) {
            if (_slices.Count == 0) return null;
            int fullH = _totalHeight + (_lastFooterBitmap != null ? _lastFooterBitmap.Height : 0);
            float scale = Math.Min((float)maxWidth / _width, (float)maxHeight / Math.Max(1, fullH));
            if (scale > 1f) scale = 1f;
            int tw = Math.Max(1, (int)Math.Round(_width * scale));
            int th = Math.Max(1, (int)Math.Round(fullH * scale));

            var thumb = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(thumb)) {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                int y = 0;
                for (int i = 0; i < _slices.Count; i++) {
                    Slice s = _slices[i];
                    float dy = y * scale;
                    float dh = Math.Max(1f, s.Height * scale);
                    g.DrawImage(s.Image, new RectangleF(0, dy, tw, dh), new RectangleF(0, s.SourceTop, _width, s.Height), GraphicsUnit.Pixel);
                    y += s.Height;
                }
                if (_lastFooterBitmap != null) {
                    g.DrawImage(_lastFooterBitmap, new RectangleF(0, y * scale, tw, Math.Max(1f, _lastFooterBitmap.Height * scale)));
                }
            }
            return thumb;
        }

        private static int DetectStaticTop(byte[] prev, int pStride, byte[] curr, int cStride, int matchW, int stepX, int height, int bgLum) {
            int maxTop = height / 4;
            int y = 0;
            int lastNonBgY = -1;
            bool hasInnerTexture = false;
            while (y < maxTop) {
                if (ComputeRowMad(prev, pStride, y, curr, cStride, y, matchW, stepX) > 2.0) break;
                if (RowHasTexture(curr, cStride, y, matchW, stepX)) {
                    hasInnerTexture = true;
                    lastNonBgY = y;
                } else if (RowDiffersFromBg(curr, cStride, y, matchW, stepX, bgLum)) {
                    lastNonBgY = y;
                }
                y++;
            }
            return (hasInnerTexture && lastNonBgY >= 11) ? (lastNonBgY + 1) : 0;
        }

        private static int DetectStaticBottom(byte[] prev, int pStride, byte[] curr, int cStride, int matchW, int stepX, int height, int stickyTop, int bgLum) {
            int maxBottom = (height - stickyTop) / 4;
            int count = 0;
            int lastNonBgCount = 0;
            bool hasInnerTexture = false;
            while (count < maxBottom) {
                int y = height - 1 - count;
                if (ComputeRowMad(prev, pStride, y, curr, cStride, y, matchW, stepX) > 2.0) break;
                if (RowHasTexture(curr, cStride, y, matchW, stepX)) {
                    hasInnerTexture = true;
                    lastNonBgCount = count + 1;
                } else if (RowDiffersFromBg(curr, cStride, y, matchW, stepX, bgLum)) {
                    lastNonBgCount = count + 1;
                }
                count++;
            }
            return (hasInnerTexture && lastNonBgCount >= 12) ? lastNonBgCount : 0;
        }

        private static bool RowDiffersFromBg(byte[] pixels, int stride, int y, int matchW, int stepX, int bgLum) {
            int row = y * stride;
            long sum = 0;
            int count = 0;
            for (int x = 0; x < matchW; x += stepX) {
                int idx = row + x * 4;
                int lum = (pixels[idx + 2] * 77 + pixels[idx + 1] * 150 + pixels[idx] * 29) >> 8;
                sum += lum;
                count++;
            }
            if (count == 0) return false;
            int mean = (int)(sum / count);
            return Math.Abs(mean - bgLum) > 10;
        }

        private static bool RowHasTexture(byte[] pixels, int stride, int y, int matchW, int stepX) {
            int row = y * stride;
            int minLum = int.MaxValue;
            int maxLum = int.MinValue;
            for (int x = 0; x < matchW; x += stepX) {
                int idx = row + x * 4;
                int lum = pixels[idx] + pixels[idx + 1] + pixels[idx + 2];
                if (lum < minLum) minLum = lum;
                if (lum > maxLum) maxLum = lum;
                if (maxLum - minLum > 36) return true;
            }
            return false;
        }

        private static double ComputeRegionMad(byte[] prev, int pStride, byte[] curr, int cStride, int prevY, int currY, int rows, int matchW, int stepX) {
            int stepY = rows > 40 ? 2 : 1;
            long sum = 0;
            long samples = 0;
            for (int r = 0; r < rows; r += stepY) {
                int pRow = (prevY + r) * pStride;
                int cRow = (currY + r) * cStride;
                for (int x = 0; x < matchW; x += stepX) {
                    int idx = x * 4;
                    sum += Math.Abs(prev[pRow + idx] - curr[cRow + idx]);
                    sum += Math.Abs(prev[pRow + idx + 1] - curr[cRow + idx + 1]);
                    sum += Math.Abs(prev[pRow + idx + 2] - curr[cRow + idx + 2]);
                    samples += 3;
                }
            }
            return samples == 0 ? 255.0 : (double)sum / samples;
        }

        private static double ComputeRowMad(byte[] prev, int pStride, int py, byte[] curr, int cStride, int cy, int matchW, int stepX) {
            int pRow = py * pStride;
            int cRow = cy * cStride;
            long sum = 0;
            long samples = 0;
            for (int x = 0; x < matchW; x += stepX) {
                int idx = x * 4;
                sum += Math.Abs(prev[pRow + idx] - curr[cRow + idx]);
                sum += Math.Abs(prev[pRow + idx + 1] - curr[cRow + idx + 1]);
                sum += Math.Abs(prev[pRow + idx + 2] - curr[cRow + idx + 2]);
                samples += 3;
            }
            return samples == 0 ? 255.0 : (double)sum / samples;
        }

        private static Bitmap Clone32bpp(Bitmap src) {
            var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp)) {
                g.DrawImageUnscaled(src, 0, 0);
            }
            return bmp;
        }

        private static Bitmap Crop32bpp(Bitmap src, int top, int height) {
            var bmp = new Bitmap(src.Width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp)) {
                g.DrawImage(src, new Rectangle(0, 0, src.Width, height), new Rectangle(0, top, src.Width, height), GraphicsUnit.Pixel);
            }
            return bmp;
        }

        private static byte[] CopyPixels(Bitmap bmp, out int stride) {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try {
                stride = Math.Abs(data.Stride);
                var buf = new byte[stride * bmp.Height];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                return buf;
            } finally {
                bmp.UnlockBits(data);
            }
        }

        public void Dispose() {
            for (int i = 0; i < _slices.Count; i++) {
                _slices[i].Image.Dispose();
            }
            _slices.Clear();
            if (_prevFrame != null) {
                _prevFrame.Dispose();
                _prevFrame = null;
            }
            if (_lastFooterBitmap != null) {
                _lastFooterBitmap.Dispose();
                _lastFooterBitmap = null;
            }
        }
    }
}
