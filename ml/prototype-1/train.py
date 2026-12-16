import torch
import torch.nn as nn
from torch.distributions import Categorical


class ActorCritic(nn.Module):
    """Shared-trunk actor-critic for discrete actions."""

    def __init__(self, obs_dim: int, n_actions: int, hidden: int = 128):
        super().__init__()
        self.trunk = nn.Sequential(nn.Linear(obs_dim, hidden), nn.Tanh(),
                                   nn.Linear(hidden, hidden), nn.Tanh())
        self.actor = nn.Linear(hidden, n_actions)  # policy logits
        self.critic = nn.Linear(hidden, 1)         # state value

    def forward(self, obs):
        h = self.trunk(obs)
        return Categorical(logits=self.actor(h)), self.critic(h).squeeze(-1)


def a2c_update(model, opt, obs, actions, returns, vf_coef=0.5, ent_coef=0.01):
    """One A2C step on a batch. obs [T,obs_dim], actions [T], returns [T] (discounted)."""
    dist, values = model(obs)
    adv = (returns - values).detach()
    loss = (-(dist.log_prob(actions) * adv).mean()
            + vf_coef * (returns - values).pow(2).mean()
            - ent_coef * dist.entropy().mean())
    opt.zero_grad()
    loss.backward()
    nn.utils.clip_grad_norm_(model.parameters(), 0.5)
    opt.step()
    return loss.item()


if __name__ == "__main__":
    m = ActorCritic(4, 2)
    opt = torch.optim.Adam(m.parameters(), lr=3e-4)
    obs = torch.randn(16, 4)
    dist, v = m(obs)
    a = dist.sample()
    assert a.shape == (16,) and v.shape == (16,)
    print("loss", a2c_update(m, opt, obs, a, torch.randn(16)))
