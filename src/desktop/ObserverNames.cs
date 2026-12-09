using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OccultOUC
{
    internal static class ObserverNames
    {
        static readonly Lazy<Dictionary<int,string>> Readings = new Lazy<Dictionary<int,string>>(LoadReadings);
        static readonly HashSet<string> Compound = new HashSet<string>((
            "欧阳 歐陽 司马 司馬 上官 诸葛 諸葛 司徒 司空 夏侯 皇甫 东方 東方 令狐 宇文 赫连 赫連 " +
            "慕容 公孙 公孫 公羊 公冶 公良 公西 公仲 公叔 公输 公輸 轩辕 軒轅 独孤 獨孤 端木 申屠 仲孙 仲孫 " +
            "百里 东郭 東郭 东门 東門 南宫 南宮 南门 南門 南郭 西门 西門 北堂 闻人 聞人 太史 太叔 太公 澹台 澹臺 " +
            "濮阳 濮陽 淳于 羊舌 羊角 左丘 梁丘 第五 壤驷 壤駟 微生 漆雕 谷梁 穀梁 钟离 鍾離 鐘離 " +
            "呼延 拓跋 巫马 巫馬 闾丘 閭丘 尉迟 尉遲 长孙 長孫 万俟 萬俟 单于 單于 乐正 樂正 颛孙 顓孫").Split(' '));
        static readonly Dictionary<string,string> Surnames = new Dictionary<string,string> {
            {"单","Shan"},{"單","Shan"},{"曾","Zeng"},{"解","Xie"},{"区","Ou"},{"區","Ou"},{"仇","Qiu"},
            {"查","Zha"},{"朴","Piao"},{"翟","Zhai"},{"缪","Miao"},{"繆","Miao"},{"盖","Ge"},{"蓋","Ge"},
            {"尉迟","Yuchi"},{"尉遲","Yuchi"},{"长孙","Zhangsun"},{"長孫","Zhangsun"},
            {"万俟","Moqi"},{"萬俟","Moqi"},{"单于","Chanyu"},{"單于","Chanyu"},{"澹台","Tantai"},{"澹臺","Tantai"}
        };

        static int Scalar(string s, int i)
        {
            return char.IsSurrogatePair(s,i) ? char.ConvertToUtf32(s,i) : s[i];
        }

        static Dictionary<int,string> LoadReadings()
        {
            var result=new Dictionary<int,string>();
            using (var stream=typeof(ObserverNames).Assembly.GetManifestResourceStream("OccultOUC.ObserverPinyin.txt")) {
                if (stream==null) throw new InvalidDataException("程序缺少姓名拼音表。");
                using (var reader=new StreamReader(stream,Encoding.UTF8)) {
                    string line;
                    while ((line=reader.ReadLine())!=null) {
                        if (line.Length==0 || line[0]=='#') continue;
                        int tab=line.IndexOf('\t');
                        string reading=line.Substring(0,tab);
                        for (int i=tab+1;i<line.Length;) {
                            int cp=Scalar(line,i); result.Add(cp,reading); i+=cp>65535?2:1;
                        }
                    }
                }
            }
            return result;
        }

        // Spaces separate Chinese observers. Preserve an already romanized
        // name such as "Alice Smith" as one person.
        internal static string[] People(string input)
        {
            var people=new List<string>();
            foreach (string group in Regex.Split((input??"").Trim(), @"[,，、;；\r\n]+")) {
                string latin="";
                foreach (string word in Regex.Split(group.Trim(), @"\s+").Where(w=>w.Length!=0)) {
                    if (word.All(IsLatinNameChar)) { latin=latin.Length==0?word:latin+" "+word; continue; }
                    if (latin.Length!=0) { people.Add(latin); latin=""; }
                    people.Add(word);
                }
                if (latin.Length!=0) people.Add(latin);
            }
            return people.ToArray();
        }

        static bool IsLatinNameChar(char c)
        {
            return c<0x0250 && (char.IsLetter(c) || c=='.' || c=='-' || c=='\'' || c==' ') || c=='’';
        }

        static string Spell(string part)
        {
            var s=new StringBuilder();
            for(int i=0;i<part.Length;) {
                int cp=Scalar(part,i); i+=cp>65535?2:1;
                string syllable;
                if (!Readings.Value.TryGetValue(cp,out syllable)) return null;
                if (s.Length!=0 && "aeo".IndexOf(syllable[0])>=0) s.Append('\'');
                s.Append(syllable);
            }
            if (s.Length!=0) s[0]=char.ToUpperInvariant(s[0]);
            return s.ToString();
        }

        static string English(string person)
        {
            if (person.All(IsLatinNameChar)) return person;
            int familyLength=person.Length>=2 && Compound.Contains(person.Substring(0,2)) ? 2 : Scalar(person,0)>65535 ? 2 : 1;
            string family=person.Substring(0,familyLength), surname;
            if (!Surnames.TryGetValue(family,out surname)) surname=Spell(family);
            string given=Spell(person.Substring(familyLength));
            return surname==null || given==null ? null : given.Length==0 ? surname : given+" "+surname;
        }

        internal static string Suggest(string input, IDictionary<string,string> profile)
        {
            var names=new List<string>();
            foreach (string person in People(input)) {
                string name;
                if (!profile.TryGetValue("spelling."+person,out name) || string.IsNullOrEmpty(name)) name=English(person);
                if (name==null) return "";
                names.Add(name);
            }
            return string.Join(", ",names);
        }

        internal static void Remember(string chinese, string english, Action<string,string> set)
        {
            string[] people=People(chinese);
            var spellings=Regex.Split(english.Trim(),@"[,，、;；\r\n]+").Select(s=>s.Trim()).ToArray();
            if (people.Length!=spellings.Length || spellings.Any(string.IsNullOrEmpty)) return;
            for(int i=0;i<people.Length;i++)
                set("spelling."+people[i],spellings[i]==English(people[i])?null:spellings[i]);
        }
    }
}
