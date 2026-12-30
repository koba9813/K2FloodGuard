using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace K2FloodGuard
{
    /// <summary>
    /// オフライン統計学習で作られた、人が読める検知ルール。
    /// キー内容・生ログ・デバイス ID はモデルに含めない。
    /// </summary>
    [DataContract]
    public sealed class LearningModel
    {
        [DataMember] public int Version { get; set; }
        [DataMember] public int WindowMs { get; set; }
        [DataMember] public int MinDowns { get; set; }
        [DataMember] public int MinDistinct { get; set; }
        [DataMember] public double MinSuspectRatio { get; set; }
        [DataMember] public double MinSequenceRatio { get; set; }
        [DataMember] public int HoldMs { get; set; }
        [DataMember] public int PositiveWindows { get; set; }
        [DataMember] public int NegativeWindows { get; set; }
        [DataMember] public int IncidentCount { get; set; }
        [DataMember] public double TrainingCoverage { get; set; }
        [DataMember] public int TrainingFalsePositives { get; set; }

        public static LearningModel Load(string path)
        {
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("Model path is required.", "path");

            FileInfo info = new FileInfo(path);
            if (!info.Exists)
                throw new FileNotFoundException("Learning model was not found.", path);
            if (info.Length > 65536)
                throw new InvalidDataException("Learning model is too large.");

            using (FileStream stream = File.OpenRead(path))
            {
                DataContractJsonSerializer serializer =
                    new DataContractJsonSerializer(typeof(LearningModel));
                LearningModel model = serializer.ReadObject(stream) as LearningModel;
                if (model == null)
                    throw new InvalidDataException("Learning model is empty.");
                model.Validate();
                return model;
            }
        }

        public void Validate()
        {
            if (Version != 1)
                throw new InvalidDataException("Unsupported learning model version.");
            if (WindowMs < 10 || WindowMs > 1000)
                throw new InvalidDataException("Invalid learning window.");
            // 学習モデルが最初の数キーで発動することを防ぐ保守的な下限。
            if (MinDowns < 6 || MinDowns > 1000)
                throw new InvalidDataException("MinDowns must be between 6 and 1000.");
            if (MinDistinct < 2 || MinDistinct > MinDowns)
                throw new InvalidDataException("Invalid distinct-key threshold.");
            if (!IsFinite(MinSuspectRatio) || MinSuspectRatio < 0.0 || MinSuspectRatio > 1.0)
                throw new InvalidDataException("Invalid suspect ratio threshold.");
            if (!IsFinite(MinSequenceRatio) || MinSequenceRatio < 0.0 || MinSequenceRatio > 1.0)
                throw new InvalidDataException("Invalid sequence ratio threshold.");
            if (HoldMs < 100 || HoldMs > 10000)
                throw new InvalidDataException("Invalid hold duration.");
            if (PositiveWindows < 0 || NegativeWindows < 0 || IncidentCount < 0)
                throw new InvalidDataException("Invalid training metadata.");
            if (!IsFinite(TrainingCoverage) || TrainingCoverage < 0.0 || TrainingCoverage > 1.0)
                throw new InvalidDataException("Invalid training coverage.");
            // 訓練データで誤検知があったモデルは自動適用しない。
            if (TrainingFalsePositives != 0)
                throw new InvalidDataException("Models with training false positives are not allowed.");
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
