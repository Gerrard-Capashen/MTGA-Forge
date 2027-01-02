using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace ForgeBridge
{
    internal static class CommanderMatLogo
    {
        private const int Width = 391;
        private const int Height = 124;
        internal const float Aspect = (float)Width / Height;

        // Full-size coverage from bridge/Launcher/forge-logo.png. Apply the source alpha
        // to a 35–79 luminance ramp, quantize to four bits, then pack the low nibble first.
        private static readonly byte[] Coverage = DecodeCoverage();

        private static byte[] DecodeCoverage()
        {
            var compressed = Convert.FromBase64String(
                "7VzLdtw2DOW+9fD/d/2UfEHP/EDt2fdY4j6xUALgEwQoyU5qT86wiTPDB4iLC4IgJde5R3mUR3mUR3mU95QAVPxn6/GBkiDcNYYE" +
                "AT5bjw+U4MO9Q3Dg7t6TiAZ/3xiiD3l3364UPDvTfdMAEO6eBu+/PIYA+F/ZBPriIDjeID5bzVlB9T3GHa1EBjzv05+t5rRg6NRp" +
                "8EjDXWAAFxzaO4KhEOo7GjwqD+GLR6Veu5AqyfSQtoUQvjaE0PwtdWz2kONR+NqeFGnAPUzUMSDaGRDN4ElvseYKF+duC/50N9oD" +
                "1+2JPz79BL2+rSj5dVmenft3WZbLhmKXJ+eG7TYQitBVELK40DEoqTREPf90xBDz9EaxN8DKUThO8Rf+s3ja5FM82HAQmovDXRSC" +
                "4ygXw8/wB/50P7KGAU2BBoE/rxzk4/e3lRqE+/sQortbewOBGxf096jtG9WSPPwY/3yPhtsilBdHqgCqBHnKb7HiBbtykIt1m7+y" +
                "ajQa7YSVJQICWuSNYiOO8DcgcW7I3ALtDNO9ASUICFc23xOblNEgBQgs9wHiIBQ/xe9IYOy6IclRCLby7hTRbkRMtRZBv2KW8+KK" +
                "GoEMhuB6GsBesEniQAPkBGpjK2XyL5WxwEbjaR3pzSMdeUzs94PhEQMbWXnzWwMhikOT0ARpUhwQzsX5Ep1E/Y9EU5JXyF+vlTGy" +
                "9RJ/wnJxZUVt+O8bNb1G3daFdSUaous11iTliQbes8ifUBNyruMl0yCqcS6WRN5GSJ//QRq2YqEbpBwrOWJseH1G1tE/8sKHrF+k" +
                "wcOKTu2WJU0dyDOz9rTNEvMwuvakWDTQWrjRakx/qOtAQ7MaKAqhv2Qa6E8MGDkobeyf2W4UYzwHbIzv+SyZGo5jSBpJ1OSjfuPs" +
                "BFYyCxm8WQ03sRpodibmCnm982rAWBZpcJAiEA+nrhutCaq6Jkap4XIYQuJM0nBD96VFQIohmESDI1faFBquHD2phmlwOSjxPsFm" +
                "gByXiJsYeT2FL89aBA7g7owrAcdhOQKSK+SJIxWvALxFwLpATwMTj3ZdORwVGq5p/8FwxGu1HFI29k4OSrQmrlRD4M9EJeNqD5nc" +
                "ONBdOGSnnQQK6nZvyBVxM2G3KHvDxpv1tqKTPVHmmWYLbG0iD9IW7XlFIM8nMOgQ8jqHuknj4ojh5HLORLOZPe2FIUao2+WGmdIN" +
                "g9XNrZSfrbsCirJfO9n+PYueLon872sXI2vt87/PVnKn/AY0dBisNPyzddwpAcpeQJ8CZS7VwXzOsjSfa+RsXLM2gsei5gm3QeRZ" +
                "dwi1A8B4WHClTtGpdt7GOnWdjYxuSgdjiaruQDlDzAu5Q7splBN2PYop1smd3trKYusjphy0nQzVaQD2m8AQwPm0u5VnV5gJlBso" +
                "0y59bfGmA0RYzSqEdmi9xqCbPNf0UKc1VZqa8gAGpcM+hf0gn9LPbPniS5x1S9KGGa1lcrEGCAyhretbJyMFLl4OUVvfzCdVl7xX" +
                "UfRvWZJNJFMGKBjyyLa3mMspbX34Z1fynPh6Lex0gHq5KUvdFD19b+beel6I68KYd91QrS00inq+YgNPFz8wIiSCmiLkBmgg9Ep7" +
                "ZUATwVVLu+7ya2hsbFcdD/JyCHxYwQO6C9Ur6SDeQpBySdYmYHUYugHVMBYEZ9PQtlG0rG8ukCuR5tW0vFNzjOogSLlQ6upUSfBF" +
                "GVAMZ0IIc46aefnpmksY8GKh6Jpvi3NcUiN5mdEXLY0+3RfhStugZHsMVN7S6W3n0vE6ZFcyioAwrLKS5gx9QBnQu9kAPmmlmUK0" +
                "VQz57QX7CCwPo1Kuz1UWzn5AR4P+NtSMhqpNqLtYyJd0OoYBm0KDMlNTNaHhpkJwExqaG6Lm6QNHpbKMxPId6dHoHWdqqiY0KDq6" +
                "xtRTGurqDi67krYrhzEBH+VqLt0oN6FBhzCloTUxZad5CBivJQXlYmaUq/hDMBVtadAXQ308a7U3E+ebaL52Vx6eaxB6uVen09D0" +
                "smnIZzZLRYumvr1i4K/t80TPzwjmcrWdQfRSaZh5kmaIPQwupESze6xCL4uNw3u5m1M9yabhiCdphpiAzB+RBi+yIhifVUu56gbd" +
                "qDcOGCF8gIbmapqfaShpkSJe5J9Op6FRXE1YR2tYCk47sMDUuQTWThVtdCP3RprNaPD9gFn+Yei3Q0NNNOuhwtxMhNzq1UaqoNJQ" +
                "Rwlr6AVEsTs5TpnYicRy2JPrDU1UGmaHIq3Io+QEKB098QDnesurDx3eT0M5aWtnU1u7PQjl4ghy3lE6ep2F99MgEIwHaEO5PQgl" +
                "Yc45R5dpHZKr01CXeWmXmpylwe4ncqS6lXr9NHSMhiba5vZB5ZM0TGNT2yHTAGA8gXs/Ddr1ygkaphBcOuGQ2VNXb76x1018hobB" +
                "7OL7wO8BkGJG/lD8x3oZRSQ+J2gY7hCM71XcKQhl+db7eesdpk7uXqbU0TBc5UjwDQgp5EDJ3NWbSG8eq1u5+aXpQ1v0cCsowVcM" +
                "UshBEL5N/xxYT9R7uaNmA9I6YMeVGgyDkIMYuouL4A30Fg3m2cfI+5ziSjIPOUlDKPOQYqCd3HS5MxpUNND3MS+jztIQ6pT0zVkL" +
                "2rzM6GeqdeZJTtvfelQaDZN3rbBropuPNBaBo1xtpqZu/Ghj2KfBvEV19aIML5noptsgUJGrYGg8yb6bUVxpn4ZZUuLzzQZdWJqe" +
                "ZF/teaOqGbC7HPZpmCUleW/26cd5GsYqLwfsLoddGiYvUNVNJwM5TsPOpSuMn00MuzRMfluBbyUqTOvgY9BreMQ4ADQdwZKk2cak" +
                "IRT/b84NeleNXlmnqa2Nng/UY7gNwWcIefjxvaHUrfn7re1j3ykpGHZoCKZlU/5PKUOuMF1JoUFi6CDYV3u1TSZPFg3WsThB4ObS" +
                "3/xl3FlSARoEVS0Lw5yGbZi4gdC8WJXikul3Gg1l9EVBqTqPPLPN8PZJuglBluZAJ8r0tAbw7JZeq539oMz4pOBt+l6lWF2tAYPW" +
                "3TjZjiKsE47RjC+EL2KsotfhDLxkyGrbMQzmABPDMFhtOnwQqpNZEAZRexDME4+ppwphUEjvVSSFUVfbHONdhNDQwqA6sqmcnHcO" +
                "QYNtNlhtTeWln3Sihldr9WkPQND2YqVFNbDUo69Tct585THRbaDBB37wxr+JS4GIdnIIPh2pDx/DjxcNQ998ZtVC80KPKzlG48rm" +
                "fcBHyj6GM8I6K+czNPvizpb4kbKL4RQNXWc+MPru4HgyFh+ddyr7HA2wH5d+is6jllReDK1O0bBffgkN1kbP5av/UnwqXYYryy+y" +
                "288uGYPqTPdBQ3UmhYi7+a21Ekr+HpruhYY2nKz9/+ThbmhwMiY2B/5P1Ol0MfagO6IBy6/cgR7lUR7lUR7lUR7lfy3/AQ==");
            using var source = new MemoryStream(compressed);
            using var deflate = new DeflateStream(source, CompressionMode.Decompress);
            using var pixels = new MemoryStream((Width * Height + 1) / 2);
            deflate.CopyTo(pixels);
            return pixels.ToArray();
        }

        internal static float Sample(float u, float v)
        {
            float x = Mathf.Clamp(u * Width - 0.5f, 0f, Width - 1f);
            float y = Mathf.Clamp(v * Height - 0.5f, 0f, Height - 1f);
            int left = (int)x;
            int top = (int)y;
            int right = Mathf.Min(left + 1, Width - 1);
            int bottom = Mathf.Min(top + 1, Height - 1);
            return Mathf.Lerp(Mathf.Lerp(Pixel(left, top), Pixel(right, top), x - left),
                Mathf.Lerp(Pixel(left, bottom), Pixel(right, bottom), x - left), y - top);
        }

        private static float Pixel(int x, int y)
        {
            int index = y * Width + x;
            return ((Coverage[index >> 1] >> (4 * (index & 1))) & 15) / 15f;
        }
    }
}
