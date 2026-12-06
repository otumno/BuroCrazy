// Файл: Candidate.cs

using System.Collections.Generic;
using Enums;
using Characters;
using Managers;

namespace Utilities
{
    [System.Serializable]
    public class Candidate
    {
        public string Name;
        public string DisplayName
        {
            get
            {
                string localized = NameData?.GetFullName();
                return string.IsNullOrWhiteSpace(localized) ? Name : localized;
            }
        }
        public Gender Gender;
        public CharacterSkills Skills;
        public int HiringCost;
        public string Bio;
        public ResumeBio GeneratedBio;
        public List<StaffAction> UniqueActionsPool = new List<StaffAction>();

        // --- НОВЫЕ ПОЛЯ ---
        public StaffController.Role Role; // Будущая роль
        public RankData Rank;             // Начальный ранг
        public int Experience;           // Начальный опыт
        public StaffController.StaffNameData NameData;   // Данные об имени для динамического отображения
        public StaffController.TraitType Trait = StaffController.TraitType.None; // Особенность персонажа
        public EmploymentAvailability Availability = EmploymentAvailability.Any; // На каких условиях можно нанять
    }
}
