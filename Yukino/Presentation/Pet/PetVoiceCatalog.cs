using System.IO;
using System.Text;

namespace Yukino.Presentation.Pet;

public sealed record PetVoiceLine(string File, string Text, int DurationMs);

/// <summary>每段录音只对应其实际日语字幕。相同动作的一组台词轮换播放。</summary>
public sealed class PetVoiceCatalog
{
    private readonly Dictionary<PetAction, List<PetVoiceLine>> _groups = new();
    private readonly Dictionary<PetAction, Queue<PetVoiceLine>> _bags = new();
    private readonly Dictionary<PetAction, string> _lastByAction = new();
    private readonly Dictionary<string, List<PetVoiceLine>> _formLines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Queue<PetVoiceLine>> _formBags = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _lastByForm = new(StringComparer.OrdinalIgnoreCase);
    private readonly PetVoiceLine?[] _greetings = new PetVoiceLine?[3];
    private readonly Random _random;
    private readonly string _directory;

    public PetVoiceCatalog(string directory, Random? random = null)
    {
        _directory = directory;
        _random = random ?? Random.Shared;

        Add(PetAction.Greet,
            ("line_normal", "お疲れ様です。"),
            ("greet_1", "……何か用ですか？"),
            ("greet_2", "ふん、また来たのね。"),
            ("greet_4", "またあなた？……まあ、いいけど。"));
        Add(PetAction.HeadPat,
            ("line_head", "……撫でるなら、優しくしてください。"),
            ("head_1", "……もう少しだけ、なら。"),
            ("head_2", "猫扱いしないでください。"),
            ("head_3", "……嫌いじゃない、けど。"),
            ("head_4", "……別に、嬉しくないけど。"),
            ("head_5", "撫でるなら、もう少し優しく。"),
            ("head_6", "……バカにしてるでしょ。"));
        Add(PetAction.Surprise,
            ("surprise_0", "……っ、いきなり何？"),
            ("surprise_1", "びっくりするじゃない。"),
            ("surprise_2", "もう……落ち着きなさい。"),
            ("surprise_3", "ひゃっ……！？"),
            ("surprise_4", "ど、どうしたのよ。"));
        Add(PetAction.Annoyed,
            ("line_annoyed", "……何度も触らないでください。"),
            ("annoy_1", "いい加減にしてください。"),
            ("annoy_2", "……距離感、というものがあります。"),
            ("annoy_3", "手、離してください。"),
            ("annoy_4", "本当に……困った人ね。"),
            ("annoy_5", "触らないで。触らないでって言ってるでしょ。"),
            ("annoy_6", "……もう、離れて。"),
            ("greet_5", "用がないなら、そっとしておいて。"));
        Add(PetAction.DragRight,
            ("drag_0", "……どこへ連れて行くの？"),
            ("drag_2", "わ、私をどこへ連れて行くつもり？"));
        Add(PetAction.Land, ("drag_1", "……ここ、落ち着かないわ。"));
        Add(PetAction.Observe,
            ("greet_6", "……視線、感じるわよ。"),
            ("hover_1", "……何？そんなに見つめないで。"));
        Add(PetAction.Happy,
            ("happy_1", "……悪くないわね。"),
            ("happy_2", "……少しだけ、嬉しいかもしれないわ。"));
        Add(PetAction.Sleepy, ("sleep_1", "……少し、眠くなってきたわ。"));
        Add(PetAction.ReadBook,
            ("book_1", "この本、一緒に読んでみる？"),
            ("book_2", "ここ、面白いわ。あなたはどう思う？"));
        Add(PetAction.TeaBreak,
            ("tea_1", "紅茶が入ったわ。熱いうちにどうぞ。"),
            ("tea_2", "あなたの分もあるわ。一緒にひと息つきましょう。"));
        Add(PetAction.FocusDone,
            ("focus_end_1", "時間よ。少し目を休めましょう。"),
            ("focus_end_2", "お疲れさま。そろそろ休憩にしましょうか。"));
        Add(PetAction.Think, ("think_1", "……少し、考えさせて。"));
        Add(PetAction.Done,
            ("done_1", "……返事、したわよ。"),
            ("done_2", "……これで、伝わったかしら。"));
        Add(PetAction.Stopped, ("stop_1", "……ここで止めるのね。"));
        Add(PetAction.Failed, ("error_1", "……うまく届かなかったみたい。もう一度、試して。"));
        Add(PetAction.WalkRight, ("walk_1", "……少し、歩こうかしら。"));
        Add(PetAction.Wake, ("return_1", "……おかえり。待ってたわけじゃないけど。"));
        Add(PetAction.Mutter,
            ("idle_0", "……静かね。"),
            ("idle_1", "紅茶が美味しい。"),
            ("idle_2", "……アンタ、またサボってるの？"),
            ("idle_3", "本でも読んだらどう？"),
            ("idle_4", "……あなた、そういうとこ、だらしないわね。"),
            ("idle_5", "ちゃんと自分で考えなさいよ。"),
            ("idle_6", "……少し、静かなのも悪くないわ。"),
            ("greet_3", "静かにして。読書中なの。"));
        _greetings[0] = Load("start_morning", "おはようございます。今日も頑張りなさい。");
        _greetings[1] = Load("start_noon", "こんにちは。お昼、食べた？");
        _greetings[2] = Load("start_night", "こんばんは。……まだ起きてるの？");

        // 各服装形态的雪乃原味台词（首次播放通过本地 GPT-SoVITS 合成并缓存）
        AddFormLines("default",
            "……用があるなら、手短に済ませてちょうだい。",
            "魚を与えるんじゃなくて、釣り方を教えるだけよ。",
            "……静かでいいわね。読書にはちょうどいいわ。");
        AddFormLines("summer_uniform",
            "暑いからって、だらしない格好しないで。",
            "……アイスティー、淹れたわ。あなたも飲む？",
            "夏は少し苦手なの。……日差しが強すぎるわ。");
        AddFormLines("winter_shirt",
            "ブレザーがないと、少し動きやすいわね。",
            "……まだ資料が終わってないの。邪魔しないで。",
            "手伝うって言うなら、……そっち、頼める？");
        AddFormLines("sweater_vest",
            "少し冷えてきたわね。……風邪、引かないでよ。",
            "このベスト、意外と悪くないわね。",
            "……温かい紅茶、淹れ直すわ。待ってて。");
        AddFormLines("twintail_dress",
            "……何よ。この髪型、そんなにおかしい？",
            "買い物に付き合ってるだけよ。……勘違いしないで。",
            "……あ、パンさん。……べ、別に欲しくなんかないわよ。");
        AddFormLines("apron",
            "料理は段取りが大事なの。……ちゃんと見てて。",
            "……味見？ 手を洗ってからにしなさい。",
            "焦げてなんかないわ。……ちょっと、香ばしいだけよ。");
        AddFormLines("burgundy_knit",
            "家にいる時くらい、少し気を抜いてもいいでしょ。",
            "……こんな日は、猫とゆっくり過ごしたいわね。",
            "急ぐ用事もないんでしょ？ ……もう少し、いてもいいわよ。");
        AddFormLines("orange_tshirt",
            "髪をまとめると、ずいぶん楽ね。",
            "……どこ見てるのよ。視線が気持ち悪いわ。",
            "たまには体を動かすのも、悪くないわね。");
        AddFormLines("tuxedo",
            "……似合ってる？ 当然よ、誰だと思ってるの。",
            "プロムの準備、……私に任せておけば大丈夫よ。",
            "……変な目で見ないで。ただの衣装よ。");
        AddFormLines("beret_date",
            "……待った？ 今日は少し、楽しみだったの。",
            "……あなたの人生、私にくれる？",
            "こうして並んで歩くのも、……悪くないわね。");
    }

    public PetVoiceLine? PickFormLine(string formId)
    {
        if (string.IsNullOrWhiteSpace(formId) || !_formLines.TryGetValue(formId, out var lines) || lines.Count == 0)
            return null;

        if (!_formBags.TryGetValue(formId, out var bag) || bag.Count == 0)
        {
            var order = lines.ToArray();
            _random.Shuffle(order);
            if (order.Length > 1 && _lastByForm.TryGetValue(formId, out var last) && order[0].Text == last)
            {
                var swap = _random.Next(1, order.Length);
                (order[0], order[swap]) = (order[swap], order[0]);
            }
            _formBags[formId] = bag = new Queue<PetVoiceLine>(order);
        }
        var selected = bag.Dequeue();
        _lastByForm[formId] = selected.Text;
        return selected;
    }

    public IEnumerable<PetVoiceLine> GetAllFormLines(string? prioritizeFormId = null)
    {
        if (!string.IsNullOrWhiteSpace(prioritizeFormId) &&
            _formLines.TryGetValue(prioritizeFormId, out var first))
        {
            foreach (var line in first) yield return line;
        }
        foreach (var (formId, lines) in _formLines)
        {
            if (string.Equals(formId, prioritizeFormId, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var line in lines) yield return line;
        }
    }

    public PetVoiceLine? Pick(PetAction action, string? formId)
    {
        if (!string.IsNullOrWhiteSpace(formId) &&
            action is PetAction.Greet or PetAction.Happy or PetAction.HeadPat or PetAction.WalkRight or PetAction.WalkLeft or PetAction.Mutter &&
            _random.NextDouble() < 0.45 &&
            PickFormLine(formId) is { } formLine)
        {
            return formLine;
        }
        return Pick(action);
    }

    public PetVoiceLine? PickGreeting(int hour)
    {
        var period = hour switch { >= 5 and < 11 => 0, >= 11 and < 18 => 1, _ => 2 };
        return _greetings[period] ?? Pick(PetAction.Greet);
    }

    public PetVoiceLine? Pick(PetAction action)
    {
        // 同一类拖动/走动换向时共享台词池。
        var group = action switch
        {
            PetAction.DragLeft => PetAction.DragRight,
            PetAction.WalkLeft => PetAction.WalkRight,
            _ => action
        };
        if (!_groups.TryGetValue(group, out var lines) || lines.Count == 0) return null;

        if (!_bags.TryGetValue(group, out var bag) || bag.Count == 0)
        {
            var order = lines.ToArray();
            _random.Shuffle(order);
            if (order.Length > 1 && _lastByAction.TryGetValue(group, out var last) && order[0].File == last)
            {
                var swap = _random.Next(1, order.Length);
                (order[0], order[swap]) = (order[swap], order[0]);
            }
            _bags[group] = bag = new Queue<PetVoiceLine>(order);
        }
        var selected = bag.Dequeue();
        _lastByAction[group] = selected.File;
        return selected;
    }

    private void AddFormLines(string formId, params string[] texts)
    {
        var list = new List<PetVoiceLine>(texts.Length);
        for (var i = 0; i < texts.Length; i++)
        {
            var text = texts[i];
            list.Add(new PetVoiceLine($"form_v2_{formId}_{i}.wav", text, Math.Clamp(2600 + text.Length * 75, 3000, 4600)));
        }
        _formLines[formId] = list;
    }

    private void Add(PetAction action, params (string File, string Text)[] entries)
    {
        var lines = new List<PetVoiceLine>(entries.Length);
        foreach (var (file, text) in entries)
            if (Load(file, text) is { } line) lines.Add(line);
        _groups[action] = lines;
    }

    private PetVoiceLine? Load(string stem, string text)
    {
        var file = stem + ".wav";
        var path = Path.Combine(_directory, file);
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream, Encoding.ASCII);
            var duration = WaveDuration(reader);
            return duration > 0 ? new PetVoiceLine(file, text, duration) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    // WAV 文件可以带有 LIST、JUNK 等附加块，不依赖固定 44 字节头。
    private static int WaveDuration(BinaryReader reader)
    {
        var stream = reader.BaseStream;
        if (stream.Length < 12 || reader.ReadUInt32() != 0x46464952) return 0; // RIFF
        long end = 8L + reader.ReadUInt32();
        if (end > stream.Length || reader.ReadUInt32() != 0x45564157) return 0; // WAVE

        long dataBytes = 0;
        uint bytesPerSecond = 0;
        ushort blockAlign = 0;
        while (stream.Position + 8 <= end)
        {
            var id = reader.ReadUInt32();
            var size = reader.ReadUInt32();
            var next = stream.Position + size;
            if (next > end) return 0;

            if (id == 0x20746D66) // fmt
            {
                if (size < 16) return 0;
                var format = reader.ReadUInt16();
                var channels = reader.ReadUInt16();
                var sampleRate = reader.ReadUInt32();
                bytesPerSecond = reader.ReadUInt32();
                blockAlign = reader.ReadUInt16();
                var sampleBits = reader.ReadUInt16();
                if (format is not (1 or 3) || channels == 0 || sampleRate == 0 || sampleBits == 0 ||
                    blockAlign != channels * ((sampleBits + 7) / 8) ||
                    bytesPerSecond != (long)sampleRate * blockAlign)
                    return 0;
            }
            else if (id == 0x61746164) // data
            {
                dataBytes += size;
            }
            stream.Position = next + (size & 1);
        }
        if (bytesPerSecond == 0 || blockAlign == 0 || dataBytes == 0 || dataBytes % blockAlign != 0)
            return 0;
        long milliseconds = (dataBytes * 1000 + bytesPerSecond - 1) / bytesPerSecond;
        return milliseconds <= int.MaxValue ? (int)milliseconds : 0;
    }
}
