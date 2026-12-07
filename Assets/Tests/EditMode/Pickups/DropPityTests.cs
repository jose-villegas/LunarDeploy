using LunarDeploy.Pickups;
using NUnit.Framework;

namespace LunarDeploy.Tests.Pickups
{
    internal class DropPityTests
    {
        [TestCase(3, 3, 3, 3, 0f)]
        [TestCase(0, 3, 1, 3, 1f)]
        [TestCase(1, 3, 1, 3, 8f / 9f)]
        [TestCase(3, 3, 2, 3, 1f / 3f)]
        public void HealthNeed_IsTheHealthMissingAcrossEveryLife(int health, int max, int lives, int maxLives, float expected)
        {
            Assert.That(DropPity.HealthNeed(health, max, lives, maxLives), Is.EqualTo(expected).Within(1e-5f));
        }

        [TestCase(0, 0, 0f)]
        [TestCase(10, 0, 1f)]
        [TestCase(5, 0, 0.5f)]
        [TestCase(5, 2, 0f)]
        [TestCase(20, 2, 0.5f)]
        public void PowerDeficit_TrailsThePaceOnly(int rounds, int level, float expected)
        {
            Assert.That(DropPity.PowerDeficit(rounds, paceRounds: 10, level, topLevel: 4), Is.EqualTo(expected).Within(1e-5f));
        }

        [Test]
        public void Boost_ScalesUpToTheCap_AndNeverPastCertainty()
        {
            Assert.That(DropPity.Boost(0.2f, 0f, 0.3f), Is.EqualTo(0.2f).Within(1e-6f));
            Assert.That(DropPity.Boost(0.2f, 1f, 0.3f), Is.EqualTo(0.26f).Within(1e-6f));
            Assert.That(DropPity.Boost(0.2f, 0.5f, 0.15f), Is.EqualTo(0.215f).Within(1e-6f));
            Assert.That(DropPity.Boost(0.9f, 1f, 0.3f), Is.EqualTo(1f));
        }
    }
}
