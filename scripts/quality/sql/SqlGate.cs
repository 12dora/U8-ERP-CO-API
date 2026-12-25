// SQL 门禁入口：读入各段文本，解析、对照快照，把结果写成 JSON。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace U8CoSqlGate
{
    public static class Gate
    {
        public static void Run(string input, string snapshot, string output)
        {
            Loose loose;
            Snapshot snap = Snapshot.Load(snapshot);
            List<Job> jobs = Load(input, loose = new Loose(snap));
            Parallel.ForEach(jobs, Parse);
            TempTables temps = new TempTables();
            foreach (Job job in jobs.Where(j => j.Reading.Tree != null))
            {
                job.Reading.Tree.Accept(new Collector(job, temps, loose));
            }
            Parallel.ForEach(jobs.Where(j => j.Reading.Tree != null), job =>
            {
                job.Reading.Tree.Accept(new Resolver(job, snap, temps, loose));
            });
            loose.Settle();
            foreach (Job job in jobs)
            {
                foreach (Finding f in job.Findings.Where(f => f.Rule == "SQL-DIRTY" && job.Writes))
                {
                    f.Message += "，同一段里有写语句";
                }
            }
            File.WriteAllText(output, JsonSerializer.Serialize(jobs.Select(Result).ToList()));
        }

        static Dictionary<string, HashSet<string>> Map(JsonElement element)
        {
            return element.EnumerateObject().ToDictionary(p => p.Name,
                p => new HashSet<string>(p.Value.EnumerateArray().Select(n => n.GetString()), StringComparer.OrdinalIgnoreCase));
        }

        static List<Job> Load(string input, Loose loose)
        {
            List<Job> jobs = new List<Job>();
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(input)))
            {
                loose.Names = Map(doc.RootElement.GetProperty("names"));
                loose.Links = Map(doc.RootElement.GetProperty("links"));
                foreach (JsonElement item in doc.RootElement.GetProperty("jobs").EnumerateArray())
                {
                    Job job = new Job { Id = jobs.Count, Raw = new List<Piece>() };
                    foreach (JsonElement part in item.GetProperty("parts").EnumerateArray())
                    {
                        string text = part[0].GetString();
                        job.Raw.Add(new Piece
                        {
                            Text = text,
                            Part = job.Raw.Count,
                            Hole = text == null ? new Hole { Label = part[1].GetString() } : null
                        });
                    }
                    job.Guards = new HashSet<string>(item.GetProperty("guards").EnumerateArray().Select(g => g.GetString()), StringComparer.OrdinalIgnoreCase);
                    job.Whole = item.GetProperty("whole").GetBoolean();
                    job.File = item.GetProperty("file").GetString();
                    jobs.Add(job);
                }
            }
            return jobs;
        }

        // 第一种外壳、其余每种外壳各最多试这么多种填法；整段文本的解析次数封顶。
        const int FirstTries = 120;
        const int NextTries = 12;
        const int MaxTries = 400;

        static void Parse(Job job)
        {
            int left = MaxTries;
            foreach (string[] shell in Shells.For(job))
            {
                List<Piece> pieces = Copy(job.Raw);
                pieces.Insert(0, new Piece { Part = -1, Text = shell[0] });
                pieces.Add(new Piece { Part = -1, Text = shell[1] });
                Reading next = Filler.Read(pieces, job.Reading == null ? FirstTries : NextTries);
                left -= next.Tries;
                job.Reading = job.Reading == null || next.Reached > job.Reading.Reached ? next : job.Reading;
                if (next.Tree != null)
                {
                    job.Reading = next;
                    job.Shell = shell[0].Length + shell[1].Length > 0;
                    job.Blind = shell[0].EndsWith(" FROM ", StringComparison.Ordinal);
                }
                if (next.Tree != null || left <= 0)
                {
                    return;
                }
            }
        }

        static List<Piece> Copy(List<Piece> raw)
        {
            return raw.Select(p => new Piece
            {
                Text = p.Text,
                Part = p.Part,
                Hole = p.Hole == null ? null : new Hole { Label = p.Hole.Label }
            }).ToList();
        }

        static Dictionary<string, object> Result(Job job)
        {
            Reading r = job.Reading;
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["ok"] = r.Tree != null;
            row["writes"] = job.Writes;
            row["findings"] = job.Findings.Select(f => Place(r, f.At, f.Rule, f.Message)).Where(p => (int)p[0] >= 0).ToList();
            if (r.Tree == null)
            {
                row["error"] = new object[] { r.Pieces[r.ErrorPart].Part, r.Pieces[r.ErrorPart].Offset + r.ErrorOffset, r.Error, r.Sure };
            }
            return row;
        }

        static object[] Place(Reading r, int at, string rule, string message)
        {
            int i = Filler.Locate(r.Starts, at);
            Piece piece = r.Pieces[i];
            return new object[] { piece.Part, piece.Offset + (piece.Hole == null ? at - r.Starts[i] : 0), rule, message };
        }
    }
}
