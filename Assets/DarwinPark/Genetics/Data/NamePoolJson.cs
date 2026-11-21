using System;
using System.Collections.Generic;

namespace DarwinPark.Genetics
{
    [Serializable]
    public class NamePoolJson
    {
        public List<string> givenNames = new List<string>();
        public List<string> legacyTemplateNames = new List<string>();
    }
}
