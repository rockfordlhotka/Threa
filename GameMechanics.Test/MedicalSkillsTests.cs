using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

[TestClass]
public class MedicalSkillsTests
{
    [TestMethod]
    [DataRow("first-aid", "First aid", SkillCategory.Knowledge, true, DisplayName = "First aid defined as Knowledge")]
    [DataRow("medical-doctor", "Medical (doctor)", SkillCategory.Other, true, DisplayName = "Medical (doctor) by id")]
    [DataRow("nurse", "Nursing", SkillCategory.Standard, true, DisplayName = "Nursing by name")]
    [DataRow("triage", "Triage", SkillCategory.Medical, true, DisplayName = "Any skill in the Medical category")]
    [DataRow("awareness", "Awareness", SkillCategory.Standard, false, DisplayName = "Not medical")]
    [DataRow("medicinal-herbs", "Herbalism", SkillCategory.Knowledge, false, DisplayName = "Similar id, not medical")]
    public void IsMedical_Skill_RecognizesMedicalSkills(string id, string name, SkillCategory category, bool expected)
    {
        Assert.AreEqual(expected, MedicalSkills.IsMedical(id, name, category));
    }
}
