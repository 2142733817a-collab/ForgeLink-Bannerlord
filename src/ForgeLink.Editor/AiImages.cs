using System;
using System.IO;
using System.Text;

namespace ForgeLink.Editor
{
    internal static class AiImages
    {
        public static string DataUrl(string imagePath)
        {
            string path = Path.GetFullPath(imagePath);
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (!File.Exists(path) || (extension != ".png" && extension != ".jpg" && extension != ".jpeg" && extension != ".webp"))
                throw new ArgumentException("请选择不超过 10 MB 的 PNG、JPG 或 WebP 图片。");
            byte[] data;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length == 0 || stream.Length > 10 * 1024 * 1024) throw new ArgumentException("请选择不超过 10 MB 的 PNG、JPG 或 WebP 图片。");
                data = new byte[checked((int)stream.Length)];
                int offset = 0;
                while (offset < data.Length)
                {
                    int read = stream.Read(data, offset, data.Length - offset);
                    if (read == 0) throw new IOException("读取图片时文件发生变化。");
                    offset += read;
                }
            }
            string mime;
            if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4e && data[3] == 0x47 &&
                data[4] == 0x0d && data[5] == 0x0a && data[6] == 0x1a && data[7] == 0x0a) mime = "image/png";
            else if (data.Length >= 3 && data[0] == 0xff && data[1] == 0xd8 && data[2] == 0xff) mime = "image/jpeg";
            else if (data.Length >= 12 && Encoding.ASCII.GetString(data, 0, 4) == "RIFF" && Encoding.ASCII.GetString(data, 8, 4) == "WEBP") mime = "image/webp";
            else throw new ArgumentException("图片格式无法识别，请选择有效的 PNG、JPG 或 WebP 文件。");
            return "data:" + mime + ";base64," + Convert.ToBase64String(data);
        }
    }
}
