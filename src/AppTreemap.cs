using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace MemDoctor
{
    // 네모 지도 배치(squarified treemap). 값은 큰 순서로 넘긴다. 결과 순서는 입력과 같다.
    static class TreemapLayout
    {
        public static List<RectangleF> Arrange(IList<double> values, RectangleF area)
        {
            var result = new List<RectangleF>(); double left = values.Sum(); int i = 0;
            while (i < values.Count)
            {
                if (left <= 0 || area.Width <= 0 || area.Height <= 0) { result.Add(new RectangleF(area.X, area.Y, 0, 0)); i++; continue; }
                bool column = area.Width >= area.Height; double side = column ? area.Height : area.Width, scale = (double)area.Width * area.Height / left; int n = 1;
                while (i + n < values.Count && Worst(values, i, n + 1, side, scale) <= Worst(values, i, n, side, scale)) n++;
                double sum = 0; for (int k = i; k < i + n; k++) sum += values[k];
                float thick = i + n == values.Count ? (column ? area.Width : area.Height) : (float)(sum * scale / side), at = 0;
                for (int k = i; k < i + n; k++)
                {
                    float length = k == i + n - 1 ? (float)side - at : (float)(sum <= 0 ? 0 : side * values[k] / sum);
                    result.Add(column ? new RectangleF(area.X, area.Y + at, thick, length) : new RectangleF(area.X + at, area.Y, length, thick)); at += length;
                }
                area = column ? new RectangleF(area.X + thick, area.Y, area.Width - thick, area.Height) : new RectangleF(area.X, area.Y + thick, area.Width, area.Height - thick);
                left -= sum; i += n;
            }
            return result;
        }
        // 한 줄에 담았을 때 가장 길쭉한 칸의 가로세로 비율
        static double Worst(IList<double> values, int start, int count, double side, double scale)
        {
            double sum = 0, max = 0, min = double.MaxValue; for (int k = start; k < start + count; k++) { double a = values[k] * scale; sum += a; max = Math.Max(max, a); min = Math.Min(min, a); }
            return sum <= 0 || min <= 0 ? double.MaxValue : Math.Max(side * side * max / (sum * sum), sum * sum / (side * side * min));
        }
    }
}
