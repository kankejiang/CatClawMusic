using System.Text;

namespace CatClawMusic.Core.Plugins;

/// <summary>
/// 换行分隔 JSON 的**分帧**（v2 协议第 2 层：规则层）。
///
/// 跨语言协议真正容易出事的地方不是字段名，而是这一层：半包、粘包、单行失控、
/// 以及"对端崩在半行上"。三条规则与 Android <c>PluginFraming.kt</c> 逐字节一致：
/// <list type="number">
/// <item>一条报文 = 一行 JSON，以 LF 结尾；报文内部不允许出现裸 LF（JSON 字符串里的换行必须转义）；</item>
/// <item>读侧按 LF 切，凑不满一条就留着等下一块 —— <see cref="Feed"/> 可以任意次数、任意切分地调用；</item>
/// <item>单行超过 <see cref="MaxLineChars"/> 整条丢弃并继续等下一条，避免失控行把宿主内存拖爆。</item>
/// </list>
///
/// 本类故意不依赖任何 IO：进程的 <c>ReadLine</c> 天然给出整行，socket 则把任意切片喂进来，
/// 两条传输由此共用同一份分帧实现（也就能在没有网络/进程的环境里单测）。
/// </summary>
public sealed class FrameDecoder
{
    /// <summary>单行字符数上限（按字符数计；UTF-8 字节只会更大，这里只求内存上界）。</summary>
    public const int MaxLineChars = 1_000_000;

    private readonly StringBuilder _buffer = new();
    private readonly int _maxLineChars;
    private bool _discarding;

    public FrameDecoder(int maxLineChars = MaxLineChars) =>
        _maxLineChars = Math.Max(1, maxLineChars);

    /// <summary>喂进一块文本，返回这次能凑齐的完整报文（0 到多条）。</summary>
    public IReadOnlyList<string> Feed(string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return Array.Empty<string>();

        var frames = new List<string>();
        int from = 0;
        while (from < chunk.Length)
        {
            int newline = chunk.IndexOf('\n', from);
            string segment = newline < 0 ? chunk[from..] : chunk[from..newline];

            if (!_discarding)
            {
                _buffer.Append(segment);
                if (_buffer.Length > _maxLineChars)
                {
                    _buffer.Clear();
                    _discarding = true;
                }
            }

            if (newline < 0) break;
            from = newline + 1;

            if (_discarding)
            {
                // 超长行到此结束：丢弃整行，从下一行重新开始。
                _discarding = false;
                continue;
            }

            string line = _buffer.ToString().Trim();
            _buffer.Clear();
            if (line.Length > 0) frames.Add(line);
        }
        return frames;
    }

    /// <summary>连接关闭/进程重启时清掉残留的半条，避免下一次会话串台。</summary>
    public void Reset()
    {
        _buffer.Clear();
        _discarding = false;
    }

    /// <summary>写侧：去掉尾随换行再补一个 LF，保证「一报文一行」。</summary>
    public static string EncodeLine(string line) =>
        (line ?? "").TrimEnd('\n', '\r') + "\n";
}
